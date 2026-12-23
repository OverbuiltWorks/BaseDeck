using System.Windows.Media;

namespace BaseDeck.Audio;

/// <summary>A program on the Mix page.</summary>
internal sealed record MixApp(string Key, string Name, string File, MixSide Side, int Percent, bool IsPlaying, bool IsMuted, bool SetsItsOwn, ImageSource? Icon);

/// <summary>
/// Game/chat mix through Windows' own volume for each program: whoever is on the other side gets quieter, by
/// level = the user's own level × the side's share. It only ever turns down.
///
/// Rules: what the user had is on disk before anything is turned down. A level that isn't what was set here last came from
/// somebody else, and becomes the user's level. A program that insists on its own level is left alone. Mute, Windows' system
/// sounds and programs that were never turned down are never written to.
/// Used from one thread; <paramref name="clock"/> gives milliseconds.
/// </summary>
internal sealed class MixCore
{
    /// <summary>Windows hands levels back almost exactly; anything further off was somebody else.</summary>
    private const float Same = 0.005f;
    private const float Step = 0.001f;
    /// <summary>Below this share, dividing by it says nothing about what somebody else had in mind.</summary>
    private const float LearnFrom = 0.05f;
    private const int FightsAllowed = 3, FightWindowMs = 10_000;
    /// <summary>Windows fades other sounds for about a second when a call starts or ends.</summary>
    internal const int FadeMs = 2000;

    private sealed class Live(IMixSession session, string key, float now)
    {
        public readonly IMixSession Session = session;
        public readonly string Key = key;
        public float Now = now;
        /// <summary>Set once BaseDeck has changed it.</summary>
        public MixEntry? Entry;
        /// <summary>The share it was last set with.</summary>
        public float Share = 1;
        public readonly List<long> Fights = [];
        public bool SetsItsOwn;
        /// <summary>The user's own level.</summary>
        public float Base => Entry?.Base ?? Now;
    }

    private readonly IMixSystem _system;
    private readonly MixJournal _journal;
    private readonly Func<long> _clock;
    private readonly Dictionary<string, Live> _live = new();
    private readonly HashSet<string> _ignored = [];
    private readonly Dictionary<string, (string? Name, ImageSource? Icon)> _looks = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MixEntry> _entries;
    private bool _moving;            // the journal on disk says so
    private bool _unwritten;         // an entry isn't on disk yet: must be before the next change
    private bool _outdated;          // the journal is behind, which can wait until things are quiet
    private long _lastChange, _fadingUntil = long.MinValue;

    public string? Endpoint { get; private set; }
    /// <summary>-100 only game … 0 both as they are … 100 only chat.</summary>
    public int Position { get; set; }
    /// <summary>What the user chose, by program; everything else goes by <see cref="MixPrograms.Default"/>.</summary>
    public Dictionary<string, MixSide> Chosen { get; set; } = [];
    public string? Problem => _journal.Problem;
    public bool Unread => _journal.Unread;
    /// <summary>A session stopped answering: look for them again.</summary>
    public bool NeedsRescan { get; private set; }
    public bool HasChanged => _entries.Count > 0;
    /// <summary>When something is to be done without a signal: write the journal, or look again after a fade.</summary>
    public long? Due => _moving || _outdated || _unwritten ? _lastChange + (Problem == null ? 1000 : 30_000) : _fadingUntil > _clock() ? _fadingUntil : null;

    public MixCore(IMixSystem system, MixJournal journal, Func<long> clock)
    {
        _system = system;
        _journal = journal;
        _clock = clock;
        (_entries, _moving) = journal.Read();
        if (_moving) foreach (var e in _entries) e.Uncertain = true;
        if (_entries.RemoveAll(e => e.Path.Length > 0 && system.IsUninstalled(e.Path)) > 0) _outdated = true;
    }

    // ---- Levels ----------------------------------------------------------------------------------

    /// <summary>How much of a side is left at a position, 0 to 100. One of the two is always 100, as on the headset's dial.</summary>
    public static int Level(int position, MixSide side) => side switch
    {
        MixSide.Game => 100 - Math.Clamp(position, 0, 100),
        MixSide.Chat => 100 + Math.Clamp(position, -100, 0),
        _ => 100,
    };

    /// <summary>As a factor for the volume. This curve is what Sonar is said to use: half way is about 10 dB down.</summary>
    public static float Share(int level) => level / (200f - level);

    /// <summary>The middle is easy to hit.</summary>
    public static int Snap(double position) => Math.Abs(position) < 4 ? 0 : (int)Math.Round(position);

    /// <summary>
    /// The dial's report, 07 45 game chat, as a position. Each side is 0 to 100 and at least one of them 100; null for
    /// anything else.
    /// </summary>
    public static int? PositionOf(int game, int chat) =>
        game is < 0 or > 100 || chat is < 0 or > 100 || (game != 100 && chat != 100) ? null : chat < 100 ? chat - 100 : 100 - game;

    private static bool Near(float a, float b) => Math.Abs(a - b) <= Same;
    private MixSide SideOf(string key) => Chosen.TryGetValue(key, out var s) ? s : MixPrograms.Default(key);
    private float ShareOf(Live l) => l.SetsItsOwn ? 1 : Share(Level(Position, SideOf(l.Key)));

    // ---- Following an output -------------------------------------------------------------------------

    /// <summary>A program was closed, or the headset unplugged, while turned down: watch for its return.</summary>
    public bool IsOwed(string endpoint) => _entries.Any(e => e.Endpoint == endpoint && IsOwed(e));
    private static bool IsOwed(MixEntry e) => e.Uncertain || !Near(e.Set, e.Base);

    public bool Watch(string endpoint)
    {
        if (Endpoint != null) Close();
        if (!_system.Open(endpoint)) return false;
        Endpoint = endpoint;
        Rescan();
        return true;
    }

    /// <summary>Programs that came, and ones that are gone; then set what needs setting.</summary>
    public void Rescan()
    {
        if (Endpoint == null) return;
        NeedsRescan = false;
        var fresh = new List<IMixSession>();
        var here = new HashSet<string>();
        foreach (var s in _system.Discover())
        {
            if (!here.Add(s.InstanceId) || _live.ContainsKey(s.InstanceId) || _ignored.Contains(s.InstanceId)) s.Dispose();
            else if (s.IsOver) { here.Remove(s.InstanceId); s.Dispose(); }
            else fresh.Add(s);
        }
        foreach (var l in _live.Values.Where(l => l.Session.IsOver || l.Session.Volume == null).ToList()) Drop(l);
        foreach (var s in fresh) Add(s, here);
        // With everything that is running accounted for, what is left belongs to programs that aren't.
        Apply();
    }

    private void Add(IMixSession s, HashSet<string> here)
    {
        // Windows' own sounds can carry the process number of a program: ask this first.
        var path = s.IsSystemSounds || s.ProcessId == 0 || s.ProcessId == Environment.ProcessId ? null : s.Path ?? MixPrograms.PathFromId(s.Id);
        if (path == null || MixPrograms.IsIgnored(MixPrograms.KeyOf(path)) || s.Volume is not float now)
        {
            if (_ignored.Count > 1000) _ignored.Clear();
            // One that only doesn't answer yet is asked again the next time.
            if (s.IsSystemSounds || (path != null && MixPrograms.IsIgnored(MixPrograms.KeyOf(path)))) _ignored.Add(s.InstanceId);
            s.Dispose();
            return;
        }
        var l = new Live(s, MixPrograms.KeyOf(path), now);
        _live[s.InstanceId] = l;
        _paths[l.Key] = path;

        var known = _entries.Where(e => e.Endpoint == Endpoint && e.Session == s.Id).ToList();
        // First what was this very session (BaseDeck was restarted), then the program's last run: Windows gives it that level again.
        var owed = known.Where(e => !IsLive(e) && (e.Instance == s.InstanceId || !here.Contains(e.Instance))).OrderByDescending(e => e.Instance == s.InstanceId).ToList();
        if (owed.FirstOrDefault(e => Fits(e, now)) is { } entry)
        {
            entry.Instance = s.InstanceId;
            entry.Set = now;
            entry.Uncertain = false;
            l.Entry = entry;
            l.Share = entry.Base > Step ? now / entry.Base : 1;
        }
        else if (known.FirstOrDefault(e => IsLive(e) && Near(e.Set, now) && !Near(e.Set, e.Base)) is { } twin)
        {
            // A second copy starts with the level of the first.
            l.Entry = new MixEntry { Endpoint = twin.Endpoint, Session = s.Id, Instance = s.InstanceId, Path = path, Original = twin.Original, Base = twin.Base, Set = now };
            l.Share = now / twin.Base;
            _entries.Add(l.Entry);
            _unwritten = true;
        }
        // Whatever else there was about it is out of date.
        if (_entries.RemoveAll(e => owed.Contains(e) && e != l.Entry) > 0 || l.Entry != null) _outdated = true;
        s.Follow();
    }
    private readonly Dictionary<string, string> _paths = new();

    private bool IsLive(MixEntry e) => _live.Values.Any(l => l.Entry == e);

    /// <summary>Is this the level BaseDeck left behind (or already put back)?</summary>
    private static bool Fits(MixEntry e, float now) => Near(now, e.Set) || Near(now, e.Base) || (e.Uncertain && now < e.Base);

    /// <summary>The program has closed its sound. Its entry stays until it is back, since Windows remembers the level.</summary>
    private void Drop(Live l)
    {
        _live.Remove(l.Session.InstanceId);
        if (l.Entry is { } e)
        {
            // Writing to a closed session may or may not reach Windows' memory; when the program returns, either level is known.
            if (l.Session.Volume is float now && Near(now, e.Set)) l.Session.SetVolume(e.Base);
            // The last copy to close is the one Windows remembers.
            _entries.RemoveAll(o => o != e && o.Endpoint == e.Endpoint && o.Session == e.Session && !IsLive(o));
            _outdated = true;
        }
        l.Session.Dispose();
    }

    /// <summary>Stop following. With the levels put back, or as they are when the output is gone.</summary>
    public void Close()
    {
        if (Endpoint == null) return;
        foreach (var l in _live.Values.ToList())
        {
            if (l.Session.IsOver) { Drop(l); continue; } // just now: what is written to it may be lost
            if (l.Entry is { } e && l.Session.Volume is float now)
            {
                if (Near(now, e.Set)) { if (Near(e.Set, e.Base) || l.Session.SetVolume(e.Base)) { e.Set = e.Base; Forget(l, onlyIfOriginal: true); } }
                else if (_clock() >= _fadingUntil) Forget(l); // somebody else has set it since
                _outdated = true;
            }
            l.Session.Dispose();
        }
        _live.Clear();
        _ignored.Clear();
        _system.Close();
        Endpoint = null;
        NeedsRescan = false;
        Settle();
    }

    private void Forget(Live l, bool onlyIfOriginal = false)
    {
        if (l.Entry is not { } e || (onlyIfOriginal && !Near(e.Original, e.Base))) return;
        _entries.Remove(e);
        l.Entry = null;
        l.Share = 1;
        _outdated = true;
    }

    // ---- Setting levels -------------------------------------------------------------------------------

    /// <summary>Windows starts or stops turning other sounds down for a call: what changes now isn't somebody's choice.</summary>
    public void Fading() => _fadingUntil = _clock() + FadeMs;

    public void Apply()
    {
        foreach (var l in _live.Values.ToList()) Sync(l);
    }

    private void Sync(Live l)
    {
        if (l.Session.Volume is not float now) { NeedsRescan = true; return; }
        l.Now = now;
        float share = ShareOf(l);
        bool changedByOthers = false;
        if (l.Entry is { } old && !Near(now, old.Set))
        {
            if (_clock() < _fadingUntil) return;
            if (l.Share >= 1 && share >= 1) { Forget(l); return; }
            changedByOthers = true;
            // Usually the volume was turned relative to what it was. But a program that sets the level it had, or one above
            // what the mix leaves, means just that level: taking it for a share would make it louder than anybody asked for.
            if (l.Share >= LearnFrom && !Near(now, old.Base))
                old.Original = old.Base = now <= l.Share ? now / l.Share : Math.Max(now, old.Base);
            old.Set = now;
            _lastChange = _clock();
            _outdated = true;
        }
        if (l.Entry == null)
        {
            if (share >= 1 || now < Step) return; // nothing to turn down
            l.Entry = new MixEntry { Endpoint = Endpoint!, Session = l.Session.Id, Instance = l.Session.InstanceId, Path = _paths[l.Key], Original = now, Base = now, Set = now };
            _entries.Add(l.Entry);
            _unwritten = true;
        }
        var e = l.Entry;
        float target = e.Base * share;
        if (Math.Abs(target - e.Set) > Step || (share >= 1 && target != e.Set))
        {
            if (changedByOthers && share == l.Share && Insists(l)) return;
            if (!Write(l, e, target)) return;
        }
        l.Share = share;
        if (share >= 1) Forget(l, onlyIfOriginal: true);
    }

    /// <summary>A program that puts its own level back every time wins: setting it again and again would be heard.</summary>
    private bool Insists(Live l)
    {
        long now = _clock();
        l.Fights.RemoveAll(t => now - t > FightWindowMs);
        l.Fights.Add(now);
        if (l.Fights.Count <= FightsAllowed) return false;
        l.SetsItsOwn = true;
        Forget(l);
        return true;
    }

    private bool Write(Live l, MixEntry e, float target)
    {
        if (target < e.Base && !Remember())
        {
            if (Near(e.Set, e.Base)) Forget(l); // never touched: there is nothing to go back from
            return false;
        }
        if (!l.Session.SetVolume(target)) { NeedsRescan = true; return false; }
        l.Now = e.Set = target;
        _lastChange = _clock();
        _outdated = true;
        return true;
    }

    /// <summary>The way back must be on disk before a level goes down; one that can't be written down isn't touched.</summary>
    private bool Remember()
    {
        if (_moving && !_unwritten) return true;
        if (!_journal.Write(_entries, moving: true)) return false;
        _moving = true;
        _unwritten = false;
        return true;
    }

    /// <summary>Things are quiet: write down exactly what was set.</summary>
    public void Settle()
    {
        if (!_moving && !_unwritten && !_outdated) return;
        _lastChange = _clock(); // a full disk isn't tried without a pause
        if (_journal.Write(_entries, moving: false)) _moving = _unwritten = _outdated = false;
    }

    // ---- What the user does -----------------------------------------------------------------------------

    public void SetSide(string key, MixSide side)
    {
        Chosen[key] = side;
        foreach (var l in _live.Values.Where(l => l.Key == key)) { l.SetsItsOwn = false; l.Fights.Clear(); }
    }

    /// <summary>The program's own volume, as in Windows' volume mixer.</summary>
    public void SetBase(string key, float level)
    {
        level = Math.Clamp(level, 0, 1);
        foreach (var l in _live.Values.Where(l => l.Key == key).ToList())
        {
            Sync(l); // so that a change from elsewhere isn't mistaken for ours
            if (l.Session.Volume is not float now) continue;
            if (l.Entry is not { } e)
            {
                e = l.Entry = new MixEntry { Endpoint = Endpoint!, Session = l.Session.Id, Instance = l.Session.InstanceId, Path = _paths[key], Original = now, Base = now, Set = now };
                _entries.Add(e);
                _unwritten = true;
            }
            (float before, e.Base) = (e.Base, level);
            _outdated = true;
            l.Share = ShareOf(l);
            if (!Write(l, e, level * l.Share)) e.Base = before;
            if (l.Share >= 1) Forget(l, onlyIfOriginal: true);
        }
    }

    /// <summary>Everything as it was before BaseDeck changed it, with the mix in the middle.</summary>
    public void PutAllBack()
    {
        Position = 0;
        foreach (var l in _live.Values.Where(l => l.Entry != null).ToList())
        {
            var e = l.Entry!;
            if (l.Session.Volume is not float now) continue; // gone: treated as such below
            if (!Near(now, e.Set)) { Forget(l); continue; } // somebody else has set it since
            if (!l.Session.SetVolume(e.Original)) continue;
            l.Now = e.Original;
            Forget(l);
        }
        foreach (var e in _entries) e.Base = e.Original;
        _entries.RemoveAll(e => !IsOwed(e));
        _outdated = true;
        _lastChange = _clock();
    }

    private (string? Name, ImageSource? Icon) LookAt(string path) => _looks.TryGetValue(path, out var look) ? look : _looks[path] = _system.Look(path);
    private string NameOf(string path) => LookAt(path).Name?.Trim() is { Length: > 0 } name ? name : MixPrograms.NameFromFile(path);

    /// <summary>For the page: what plays first, then by name.</summary>
    public List<MixApp> Apps()
    {
        var apps = new List<MixApp>();
        foreach (var g in _live.Values.GroupBy(l => l.Key))
        {
            var path = _paths[g.Key];
            apps.Add(new(g.Key, NameOf(path), System.IO.Path.GetFileName(path), SideOf(g.Key),
                (int)Math.Round(g.Max(l => l.Base) * 100), g.Any(l => l.Session.IsPlaying), g.All(l => l.Session.IsMuted), g.Any(l => l.SetsItsOwn), LookAt(path).Icon));
        }
        // Two programs with one name: say which is which.
        foreach (var same in apps.GroupBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToList())
            apps[apps.IndexOf(same)] = same with { Name = $"{same.Name} ({same.File})" };
        return apps.OrderByDescending(a => a.IsPlaying).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Programs that were closed while turned down. Windows starts them that way, and they are put back when they play again.</summary>
    public List<string> ClosedWhileDown() => _entries
        .Where(e => e.Endpoint == Endpoint && e.Path.Length > 0 && IsOwed(e) && !_live.Values.Any(l => l.Key == MixPrograms.KeyOf(e.Path)))
        .Select(e => NameOf(e.Path)).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Chat programs that play somewhere else, where the mix doesn't reach them.</summary>
    public List<(string Name, string Output)> ChatElsewhere() => _system.Elsewhere()
        .Where(x => SideOf(MixPrograms.KeyOf(x.Path)) == MixSide.Chat && !_live.Values.Any(l => l.Key == MixPrograms.KeyOf(x.Path) && l.Session.IsPlaying))
        .Select(x => (NameOf(x.Path), x.Output)).Distinct().ToList();

    /// <summary>
    /// After a crash, or before BaseDeck is removed: put back what can be. Returns the programs that aren't running and that
    /// Windows will start quieter than they were.
    /// </summary>
    public static List<string> PutBackWhatIsLeft(IMixSystem system, string journalFile)
    {
        var core = new MixCore(system, new MixJournal(journalFile), () => Environment.TickCount64);
        foreach (var endpoint in core._entries.Select(e => e.Endpoint).Distinct().ToList())
        {
            if (core.Watch(endpoint)) core.Close();
        }
        return core._entries.Where(e => e.Path.Length > 0 && IsOwed(e)).Select(e => core.NameOf(e.Path)).Distinct().ToList();
    }
}

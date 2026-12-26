using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Eq;
using BaseDeck.Games;
using BaseDeck.Presets;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>
/// Not a test but a tool, run by hand: hundreds of random things in a row happen to the real window, from the user, Windows,
/// games, GG, the headset and a bad USB port, and then everything goes quiet. What must always hold is checked with every
/// command, the rest when it is quiet. Everything is simulated, as in the tests. A seed repeats the events, but not to the
/// millisecond, so what it finds needs a small test of its own.
/// </summary>
internal static class Chance
{
    /// <summary>
    /// `BaseDeck.Tests chance seed minutes [trouble]`. Trouble is any of f (late, lost, doubled, garbled and failing USB traffic),
    /// r (restarts and crashes), d (files locked by another program), z (settings that read as zero right after linking) and
    /// l (presses any control at all, so that only the worst can be checked); - for none. Without it: frdz.
    /// </summary>
    internal static int Run(string[] args)
    {
        var d = new Driver(int.Parse(args[1]), args.ElementAtOrDefault(3) ?? "frdz");
        try { Ui.Run(() => d.Run(TimeSpan.FromMinutes(int.Parse(args[2])))).Wait(); }
        catch (Exception e) { Console.WriteLine($"!! seed {args[1]}: the driver broke: {e.GetBaseException()}"); return 2; }
        return d.Problems == 0 ? 0 : 1;
    }

    private sealed class Driver(int seed, string options)
    {
        private const string AlphaExe = @"D:\A\a.exe", BetaExe = @"D:\B\b.exe", ChatExe = @"C:\Apps\Discord.exe", MusicExe = @"C:\Apps\Spotify.exe", BrowserExe = @"C:\Programs\Browser\browser.exe";
        // A sound of a game, or one that is only compared, is known by its last band; the user never chooses one like it, nor noise control
        // or sidetone off, nor the sound modes Flat and Bass. So whatever of that is still there afterwards was left behind.
        private const string Config = """
            {"TrayHintShown":true,"WelcomeSeen":true,"ShowVolumePopup":false,"LastPreset":"Warm","LastPresetKey":"BaseDeck|Warm","Games":[
              {"Name":"Alpha","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Footsteps","Noise":0,"Sidetone":0},
              {"Name":"Beta","Path":"D:\\B\\b.exe","Preset":"BaseDeck|Airy","Sidetone":0},
              {"Name":"Gamma","Path":"D:\\C\\c.exe","Preset":"Station|1"}]
            """;
        private static readonly string[] OwnPresets = ["Balanced", "Warm", "Film", "Soft treble"];
        private static readonly HashSet<byte> OwnEnds = [27, 20, 18]; // +3.5, 0 and -1: the last band of the user's own
        private static readonly RunningProgram[] GamePrograms = [new(10, "a.exe", AlphaExe), new(20, "b.exe", BetaExe), new(30, "c.exe", @"D:\C\c.exe")];
        private static readonly RunningProgram Browser = new(90, "browser.exe", BrowserExe), Self = new(0, "BaseDeck.exe") { Own = true };

        internal int Problems;
        private readonly Random _r = new(seed);
        private readonly bool _loose = options.Contains('l'), _faults = options.Contains('f'), _restarts = options.Contains('r'), _files = options.Contains('d'), _zeros = options.Contains('z');
        private readonly Queue<string> _trace = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private ChanceStation _s = null!;
        private bool _plugged = true, _inUse;
        private SimulatedAudio _audio = null!;
        private SimulatedMix _mix = null!;
        private SimulatedPrograms _programs = null!;
        private Sound.SimulatedVoice _voice = null!;
        private VolumeTests.FakeInput _input = null!;
        private MainWindow _w = null!;
        private bool _gg, _locked, _userAway, _asleep;
        private TimeSpan _idle;
        private readonly Dictionary<string, (SimulatedMix.Session? S, float Own)> _apps = [];
        private bool _tainted; // something was chosen that this can't follow, so only what the window shows is checked
        private Task _blind = Task.CompletedTask;
        private int _events;

        // What the user is entitled to.
        private (byte[] Eq, int Slot)? _ownEq;
        private int? _ownNoise = 2, _ownSide = 1, _ownGain = 2;
        private long _troubleAt = -100_000, _gameAt = -100_000;
        private double _loudest = 50; // percent the user has asked for, or had
        private readonly List<(long At, bool Changed, bool Leaving)> _saved = [];
        private bool _leaving;
        private double _busiest;
        private string _now = "";

        private long T => _clock.ElapsedMilliseconds;
        private static Task Wait(int ms) => Task.Delay(ms);
        private bool Is(int percent) => _r.Next(100) < percent;
        private T1 One<T1>(IReadOnlyList<T1> of) => of[_r.Next(of.Count)];

        private void Say(string what)
        {
            _now = what;
            Session();
            lock (_trace) { _trace.Enqueue($"{T,8} {what}"); if (_trace.Count > 1500) _trace.Dequeue(); }
        }

        private int _uiThread;
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
        /// <summary>How long the window's thread has worked so far: on a busy PC it can also wait for its turn.</summary>
        private TimeSpan UiWork()
        {
            using var me = Process.GetCurrentProcess();
            foreach (ProcessThread t in me.Threads) if (t.Id == _uiThread) return t.TotalProcessorTime;
            return default;
        }

        private string _session = "";
        /// <summary>What is written down for after the game, whenever that changes.</summary>
        private void Session()
        {
            if (_w == null) return;
            string now;
            try
            {
                var g = (GameSession?)Private("_session");
                now = $"[eq {(g?.Eq is { } e ? $"{string.Join(' ', e.Gains.Select(x => x * 2 + 20))} slot {e.Slot} {e.Title}" : "-")} set {g?.SlotSet} written {g?.CurveWritten} hand {g?.ByHand} live {g?.Live} noise {g?.Noise.Before}/{g?.Noise.Sent}/{g?.Noise.ByHand} side {g?.Sidetone.Before}/{g?.Sidetone.Sent}/{g?.Sidetone.ByHand}] shown {string.Join(' ', ((double[])Private("_gains")!).Select(x => x * 2 + 20))} slot {Private("_soundSlot")} choice {Private("_soundChoice")} applying {Private("_applyingEq")} busy {Private("_gameBusy")} conn {Private("_connecting")} kept {Private("_keptAfterGame")}";
            }
            catch (Exception) { return; } // it was changing just then
            if (now == _session) return;
            _session = now;
            lock (_trace) _trace.Enqueue($"{T,8}   {now}");
        }

        private void Bad(string what)
        {
            if (Interlocked.Increment(ref Problems) > 100) return;
            Console.WriteLine($"!! seed {seed} {options} at {T} ({_events} events): {what}");
        }

        private void Story(int n)
        {
            string[] t;
            lock (_trace) t = _trace.TakeLast(n).ToArray();
            Console.WriteLine("   " + string.Join("\n   ", t));
        }

        // ---- Setting up ----------------------------------------------------------------------------

        private AppServices Services() => new()
        {
            OpenStation = () => _inUse && _plugged ? throw new StationUnavailableException("Another program is keeping the base station to itself.") : _plugged ? _s.Open() : null,
            Audio = _audio, VolumeInput = () => _input = new(), Mix = () => _mix, GgRunning = () => _gg, ShowTray = false, Copy = _ => true, BlindFade = TimeSpan.FromMilliseconds(5),
            PcIdle = () => _idle, StartAtSignIn = new WindowTests.FakeStart(false), Programs = () => _programs,
            GameTimes = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(2000), TimeSpan.FromMilliseconds(100)),
            StartTime = TimeSpan.FromMilliseconds(300), ReconnectEvery = TimeSpan.FromMilliseconds(600), Voice = _voice, VoiceHurry = 0.05, OpenLink = _ => true, Documents = AppEnv.DataDir + "-docs",
        };

        private void WriteSettings()
        {
            string more = $",\"MixDial\":{(Is(50) ? "true" : "false")},\"ScreenOffMinutes\":{(Is(60) ? 5 : 0)},\"Dial\":{One(["null", "\"volume\"", "\"chatmix\""])},\"Voice\":{{\"On\":{(Is(40) ? "true" : "false")},\"Used\":true}}}}";
            File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), Config + more);
        }

        private async Task Open()
        {
            _leaving = true;
            _w = new MainWindow(Services());
            Ui.ShowOffScreen(_w);
            await Ui.Idle();
            _leaving = false;
        }

        internal async Task Run(TimeSpan time)
        {
            foreach (var f in Directory.GetFiles(AppEnv.DataDir)) File.Delete(f);
            if (Directory.Exists(PresetLibrary.MineDir)) Directory.Delete(PresetLibrary.MineDir, true);
            _s = new() { Random = new(seed + 1), Echo = Is(50) };
            _s.Before = OnCommand;
            _audio = new(); _mix = new() { Twice = Is(30), RemembersLate = Is(50) }; _programs = new() { Front = Self }; _voice = new();
            if (Is(25)) _audio.Output!.Holds = true;
            PresetLibrary.SaveMine("Mine", [1, 0, 0, -1, 0, 0, 2, 0, 0, 3.5]);
            _apps["game"] = (_mix.Start(AlphaExe, level: 0.8f), 0.8f);
            _apps["chat"] = (_mix.Start(ChatExe, "Discord", 0.9f), 0.9f);
            _apps["music"] = (_mix.Start(MusicExe, "Spotify", 0.45f), 0.45f);
            WriteSettings();
            Prompt.Show = w => { bool yes = Is(60); Dispatcher.CurrentDispatcher.BeginInvoke(() => { try { w.Close(); } catch (InvalidOperationException) { } }); return yes; };
            var ui = Dispatcher.CurrentDispatcher;
            _uiThread = GetCurrentThreadId();
            DispatcherUnhandledExceptionEventHandler caught = (_, a) => { a.Handled = true; Bad($"exception after '{_now}': {a.Exception}"); Story(25); };
            ui.UnhandledException += caught;
            EventHandler<UnobservedTaskExceptionEventArgs> unseen = (_, a) => { if (!_faults) Bad("unobserved: " + a.Exception.GetBaseException()); a.SetObserved(); };
            TaskScheduler.UnobservedTaskException += unseen;
            using var stop = new CancellationTokenSource();
            var watch = new Thread(() => Watchdog(ui, stop.Token)) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            watch.Start();
            var pipe = Task.Run(() => PipeClient(stop.Token));
            try
            {
                await Open();
                await Settle(first: true);
                for (int round = 1; T < time.TotalMilliseconds && Problems < 40; round++)
                {
                    int problems = Problems;
                    _tainted = false;
                    SetFaults(_faults && !Is(35));
                    Say($"--- round {round}, of a thousand: late {_s.Late} lost {_s.Lost} double {_s.Double} garble {_s.Garble} fail {_s.FailWrite} hang {_s.HangWrite}");
                    int gap = One([10, 60, 200, 700]);
                    for (int i = 0, n = _r.Next(20, 120); i < n; i++)
                    {
                        await Event();
                        _events++;
                        if (!Is(35)) await Wait(_r.Next(gap) + (Is(5) ? 3000 : 0));
                        while (_s.Wrong.TryDequeue(out var wrong)) Bad(wrong);
                    }
                    await Settle();
                    if (Problems > problems) { Story(400); lock (_s.Lock) BringBack(); } // or the next round finds the same again
                    if (round % 10 == 0) Numbers();
                }
            }
            finally
            {
                stop.Cancel();
                Say("closing for good");
                await Leave(() => _w.ForceClose());
                ui.UnhandledException -= caught;
                TaskScheduler.UnobservedTaskException -= unseen;
            }
            Numbers();
            CheckSaves();
        }

        private void Numbers()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var me = Process.GetCurrentProcess();
            Console.WriteLine($".. seed {seed} {options}: {_events} events in {T / 60000.0:0} min, {_s.Commands} commands, {_s.Queries} queries, {_saved.Count} saves; {GC.GetTotalMemory(true) / 1048576.0:0.0} MB managed, "
                + $"{me.PrivateMemorySize64 / 1048576} MB private, {me.Threads.Count} threads, {me.HandleCount} handles; the window's thread worked for up to {_busiest:0} ms at a time");
        }

        private void Watchdog(Dispatcher ui, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                using var done = new ManualResetEventSlim();
                string before = _now; bool leaving = _leaving;
                var work = UiWork();
                ui.BeginInvoke(DispatcherPriority.Send, () => done.Set());
                if (!done.Wait(20_000)) { Bad($"the window hangs since '{before}', now '{_now}'"); return; }
                double ms = (UiWork() - work).TotalMilliseconds;
                if (!leaving && !_leaving)
                {
                    _busiest = Math.Max(_busiest, ms);
                    if (ms > 400) { Bad($"the window was blocked by {ms:0} ms of work around '{before}' / '{_now}'"); Story(14); }
                }
                Thread.Sleep(20);
            }
        }

        private void SetFaults(bool on)
        {
            (_s.Late, _s.Lost, _s.Double, _s.Garble, _s.FailWrite, _s.HangWrite, _s.FailPicture) = !on ? default
                : (Is(50) ? _r.Next(300) : 0, Is(50) ? _r.Next(300) : 0, Is(50) ? _r.Next(500) : 0, Is(30) ? _r.Next(60) : 0, Is(50) ? _r.Next(200) : 0, Is(20) ? _r.Next(60) : 0, Is(50) ? 400 : 0);
            if (on) _troubleAt = long.MaxValue / 2; else if (_troubleAt > T) _troubleAt = T;
        }

        // ---- The base station's side --------------------------------------------------------------------

        private long _raisedAt;
        private long _askedAt;
        private void Louder(double percent) { _askedAt = T; _loudest = Math.Max(_loudest, percent); }

        private void OnCommand(byte[] p, ChanceStation.Held now)
        {
            Session();
            lock (_trace) { _trace.Enqueue($"{T,8}      > {Convert.ToHexString(p)}"); if (_trace.Count > 1500) _trace.Dequeue(); }
            if (p[0] == 0x25)
            {
                double to = VolumeBridge.RawToPercent(p[1]), from = VolumeBridge.RawToPercent(now.Volume);
                if (to > from && to > _loudest + 1) Bad($"volume raised from {from} to {to} %, asked for at most {_loudest} (after '{_now}')");
                if (to > from) _raisedAt = T;
            }
            else if (p[0] == 0x27 && p[1] == 2 && now.Gain != 2 && now.Volume < 39 && T - _raisedAt > 2000) Bad($"gain High at raw volume {now.Volume} (after '{_now}')");
            else if (p[0] == 0x09)
            {
                bool same = now.Kept == _s.Flash.Kept;
                _saved.Add((T, !same, _leaving || _asleep));
                _mayBeUnsaved = false;
                if (!_loose && !_tainted)
                {
                    string? left = Leftover(_s.HeadsetOn && !_leaving ? now : now with { Noise = 2, Sidetone = 1 }); // those are the headset's own
                    if (left != null) Bad($"saved to flash: {left} ({now}) after '{_now}'");
                }
            }
        }

        /// <summary>What of a game or of a comparison there is in this.</summary>
        private static string? Leftover(ChanceStation.Held h) =>
            !OwnEnds.Contains(h.Eq[9]) || h.Eq.All(b => b == 20) ? "an EQ that isn't the user's" : h.Slot is 0 or 1 ? "a sound mode that isn't the user's" : h.Noise == 0 ? "a game's noise control" : h.Sidetone == 0 ? "a game's sidetone" : null;

        private void CheckSaves()
        {
            var free = _saved.Where(x => !x.Leaving).ToList();
            for (int i = 1; i < free.Count; i++) if (free[i].At - free[i - 1].At < 29_000 && !_restarts && !_asleepOnce) { Bad($"two saves within {free[i].At - free[i - 1].At} ms"); break; }
            for (int i = 0; i < _saved.Count; i++)
            {
                int hour = _saved.Skip(i).TakeWhile(x => x.At < _saved[i].At + 3_600_000).Count();
                if (hour > 130) { Bad($"{hour} saves in an hour"); break; }
            }
            Console.WriteLine($".. seed {seed}: {_saved.Count} saves, {_saved.Count(x => !x.Changed)} of them without a change, {_saved.Count(x => x.Leaving)} when leaving");
        }
        private bool _asleepOnce;
        private bool _mayBeUnsaved; // BaseDeck ended before it could save, and nobody else knows

        // ---- What happens ------------------------------------------------------------------------------

        private bool Shows(string notice) => _w.Notices.IsShown(notice);
        private bool Trouble(int ms = 4000) => T - _troubleAt < ms || _tainted;
        private bool GameAbout => _programs.Open.Any(p => GamePrograms.Any(g => g.Pid == p.Pid)) || T - _gameAt < 6000 || Shows("game") || _w.TrayText().Contains("Profile");
        private bool Usable => _w.ConnText.Text == "Connected" && _w.VolSlider.IsEnabled && !_asleep && !_userAway;
        private bool Quiet => Usable && !Trouble() && !GameAbout && _blind.IsCompleted;
        private byte[] Shown => Enumerable.Range(0, 10).Select(i => HardwareEq.Encode(_w.EqValue(i))).ToArray();

        private async Task Event()
        {
            int n = _r.Next(_loose ? 150 : 118);
            // The comparison's window is in front of the main one, which takes no clicks then. The keys, the pop-up in the tray, the headset and Windows go on.
            if (!_blind.IsCompleted && n is < 40 or 85 or 86 or 98 or 112 or 113 or 116 or 117 or >= 118)
            {
                if (n < 8) { Say("a favourite in the tray"); _w.PlayFavourite("BaseDeck|" + One(OwnPresets)); }
                else if (n < 12) { var b = One([_w.NcAnc, _w.NcTr]); if (b.IsEnabled) { Say($"tray: {b.Content}"); b.IsChecked = true; _ownNoise = null; } }
                else if (n < 16) { var b = One([_w.St1, _w.St2]); if (b.IsEnabled) { Say($"tray: sidetone {b.Content}"); b.IsChecked = true; _ownSide = null; } }
                return;
            }
            switch (n)
            {
                case < 8: // an EQ preset
                {
                    if (!_w.SmCustom.IsEnabled) break;
                    var name = Is(20) ? "Mine" : One(OwnPresets);
                    var p = _w.PresetList.Items.Cast<EqPreset>().FirstOrDefault(x => x.Name == name);
                    if (p == null) break;
                    Say($"choose {name}");
                    bool quiet = Quiet;
                    if (_w.PresetList.SelectedItem == p) _w.PlayFavourite(p.Key); else _w.PresetList.SelectedItem = p;
                    _ownEq = quiet ? (p.HardwareGains.Select(HardwareEq.Encode).ToArray(), 4) : null;
                    break;
                }
                case < 16: // a slider
                {
                    if (!_w.SmCustom.IsEnabled || !_blind.IsCompleted) break;
                    bool quiet = Quiet;
                    int band = _r.Next(6); double db = _r.Next(-20, 21) / 2.0;
                    Say($"band {band} to {db}");
                    if (!_loose && !_w.IsVisible) break;
                    for (int i = Is(40) ? 4 : 0; i > 0; i--) { _w.SetBand(band, _r.Next(-20, 21) / 2.0); await Wait(_r.Next(60)); quiet &= Quiet; }
                    _w.SetBand(band, db);
                    _ownEq = quiet && OwnEnds.Contains(Shown[9]) ? (Shown, 4) : null;
                    break;
                }
                case < 20:
                    if (!_w.UndoBtn.IsEnabled || !_blind.IsCompleted) break;
                    var button = Is(60) || !_w.RedoBtn.IsEnabled ? _w.UndoBtn : _w.RedoBtn;
                    Say(button == _w.UndoBtn ? "undo" : "redo");
                    { bool quiet = Quiet; Click(button); _ownEq = quiet ? (Shown, 4) : null; }
                    break;
                case < 24:
                    if (!_w.CompareBtn.IsEnabled || !_blind.IsCompleted) break;
                    Say("compare"); Click(_w.CompareBtn);
                    break;
                case < 27:
                {
                    var b = One([_w.SmCustom, _w.SmFocus, _w.SmSmiley]);
                    if (!b.IsEnabled || !_blind.IsCompleted) break;
                    Say($"sound mode {b.Content}");
                    bool quiet = Quiet;
                    b.IsChecked = true;
                    _ownEq = quiet && _ownEq is { } e ? (e.Eq, b == _w.SmCustom ? 4 : b == _w.SmFocus ? 2 : 3) : null;
                    break;
                }
                case < 31:
                {
                    var (b, v) = One([(_w.NcAnc, 2), (_w.NcTr, 1)]);
                    if (!b.IsEnabled) break;
                    Say($"noise {v}");
                    bool quiet = Quiet;
                    b.IsChecked = true;
                    _ownNoise = quiet ? v : null;
                    break;
                }
                case < 35:
                {
                    int v = _r.Next(1, 4);
                    var b = new[] { _w.St0, _w.St1, _w.St2, _w.St3 }[v];
                    if (!b.IsEnabled) break;
                    Say($"sidetone {v}");
                    bool quiet = Quiet;
                    b.IsChecked = true;
                    _ownSide = quiet ? v : null;
                    break;
                }
                case < 37:
                    if (!_w.GainLow.IsEnabled) break;
                    bool high = Is(50);
                    Say(high ? "gain high" : "gain low");
                    (high ? _w.GainHigh : _w.GainLow).IsChecked = true;
                    _ownGain = Quiet ? high ? 2 : 1 : null;
                    break;
                case < 40:
                {
                    var s = One([_w.LedSlider, _w.AutoOffSlider, _w.MicSlider, _w.TrSlider]);
                    if (!s.IsEnabled) break;
                    double v = Math.Round(s.Minimum + _r.NextDouble() * (s.Maximum - s.Minimum));
                    Say($"{s.Name} {v}"); s.Value = v;
                    break;
                }
                case < 44: // the volume, in the window
                {
                    if (!_w.VolSlider.IsEnabled) break;
                    int v = _r.Next(0, 101);
                    Say($"volume {v}"); Louder(v); _w.VolSlider.Value = v;
                    break;
                }
                case < 49:
                {
                    int k = _r.Next(-4, 5); int times = Is(20) ? 8 : 1;
                    Say($"volume keys {k} x{times}");
                    for (; times > 0; times--)
                    {
                        if (k > 0) Louder(Math.Min(100, Math.Max(_w.VolSlider.Value, _loudest) + 100.0 * k * VolumeBridge.KeyStep / 56 + 1));
                        _input.Key(k);
                    }
                    break;
                }
                case < 51:
                {
                    int v = _r.Next(0, 101); bool sure = Is(50);
                    Say($"Windows' slider {v} {sure}"); Louder(sure ? v : Math.Min(v, _loudest + 10));
                    _input.Slider(v, sure);
                    break;
                }
                case 51: Say("mute button"); if (_w.MuteBtn.IsEnabled) Click(_w.MuteBtn); break;
                case < 55: // the knob, always louder than anything asked before
                {
                    int raw = _r.Next(0, 57);
                    Say($"knob {raw}");
                    Louder(VolumeBridge.RawToPercent(raw));
                    lock (_s.Lock) _s.Now.Volume = raw;
                    _s.Push(0x25, (byte)raw);
                    break;
                }
                case < 58: // buttons on the headset
                    if (!_s.HeadsetOn) break;
                    if (Is(50))
                    {
                        int v = _r.Next(1, 3);
                        Say($"headset button: noise {v}");
                        bool quiet = Quiet;
                        _menu.Add("noise"); lock (_s.Lock) _s.Now.Noise = v;
                        _s.Push(0xBD, (byte)v);
                        _ownNoise = quiet ? v : null;
                    }
                    else { _s.MicMuted = !_s.MicMuted; Say($"headset button: mute {_s.MicMuted}"); _s.Push(0xBB, (byte)(_s.MicMuted ? 1 : 0)); }
                    break;
                case < 60: // the base station's own menu
                {
                    Say("station menu");
                    bool quiet = Quiet;
                    if (Is(50)) { int v = _r.Next(2, 5); _menu.Add("slot"); lock (_s.Lock) _s.Now.Slot = v; _s.Push(0x2E, (byte)v); _ownEq = quiet && _ownEq is { } e ? (e.Eq, v) : null; }
                    else { int v = _r.Next(1, 4); _menu.Add("side"); lock (_s.Lock) _s.Now.Sidetone = v; _s.Push(0x39, (byte)v); _ownSide = quiet ? v : null; }
                    break;
                }
                case < 65: SwitchHeadset(!_s.HeadsetOn); break;
                case < 67: _s.Battery = _r.Next(0, 9); _s.Spare = _r.Next(0, 9); _s.Charging = Is(30); Say("battery"); _s.Push(0xB7, (byte)_s.Battery, (byte)_s.Spare, (byte)(!_s.HeadsetOn ? 1 : _s.Charging ? 2 : 8)); break;
                case < 70: // the cable
                    if (_plugged && Is(70)) await Unplug(Is(50)); else Plug();
                    break;
                case 70: _inUse = !_inUse && Is(50); Say($"in use by another program: {_inUse}"); break;
                case < 77: // games come and go
                {
                    var g = One(GamePrograms);
                    Say($"game {g.Exe} in front"); _gameAt = T; _programs.Show(g);
                    break;
                }
                case < 82: CloseGame(One(GamePrograms)); break;
                case < 85: _programs.Show(One([Browser, Self])); Say("another window"); break;
                case 85: Say("pause profile"); _w.PauseGame(Is(50)); break;
                case 86:
                    if (!_loose || !Is(30)) break;
                    Say("KEEP for or after the game"); _tainted = true;
                    if (Is(50)) _w.KeepForGame(); else _w.KeepAfterGame();
                    break;
                case < 90: _gg = !_gg; Say($"GG {_gg}"); if (_gg || Is(50)) lock (_s.Lock) _s.Sonar = _s.ChatMix = _gg; _ = _w.PollBatteryAsync(); break; // GG runs for longer than the 20 seconds between two looks
                case < 95: // the dial
                {
                    lock (_s.Lock)
                    {
                        if (!_s.ChatMix) break;
                        int p = One([0, 100, -100, _r.Next(-100, 101)]);
                        (_s.MixGame, _s.MixChat) = (p > 0 ? 100 - p : 100, p < 0 ? 100 + p : 100);
                        Say($"dial {_s.MixGame}/{_s.MixChat}");
                    }
                    _s.Push(0x45, (byte)_s.MixGame, (byte)_s.MixChat);
                    break;
                }
                case < 98: { int p = _r.Next(-100, 101); Say($"mix {p}"); _w.MoveMix(p); break; }
                case 98: Say("mix dial"); _ = _w.ChooseMixDialAsync(Is(50)); break;
                case < 102: Apps(); break;
                case 102: _idle = TimeSpan.FromMinutes(_r.Next(2) * 6); _locked = Is(50); Say($"idle {_idle.TotalMinutes} locked {_locked}"); _w.SetLocked(_locked); break;
                case 103: _audio.SetDefault(One(["speakers", "sim-out", null])); Say($"default output {_audio.DefaultId}"); break;
                case 104: _mix.Gone = Is(30); Say($"mix gone {_mix.Gone}"); _mix.Raise(MixSignal.Lost); _audio.RaiseDevicesChanged(); break;
                case 105: Say("Windows changes the endpoint"); { float l = (float)_r.NextDouble(); bool m = Is(20); if (_audio.Output!.Holds) Louder(100 * l + 1); _audio.Output.Change(m, l); } break;
                case 106: Say("poll"); _ = _w.PollBatteryAsync(); _ = _w.PollVolumeAsync(); break;
                case < 109: await Sleep(); break;
                case 109: await OtherUser(); break;
                case < 112: Blind(); break;
                case < 114: Page(); break;
                case 114: if (_restarts) await Restart(); break;
                case 115: if (_files) Files(); break;
                case 116: Say("tray"); _ = _w.TrayText(); if (_w.IsVisible && Is(50)) _w.Hide(); else if (!_w.IsVisible) _w.Show(); break;
                case 117: Say("restore the backup"); if (!Is(20)) break; _tainted = true; _ownEq = null; _ownNoise = _ownSide = _ownGain = null; _ = _w.RestoreBackupAsync(); break;
                default: Anything(); break;
            }
        }

        private void SwitchHeadset(bool on)
        {
            if (on == _s.HeadsetOn) return;
            Say($"headset {(on ? "on" : "off")}");
            _s.HeadsetOn = on;
            if (on && _zeros) _s.ZeroUntil = Environment.TickCount64 + _r.Next(1500);
            if (Is(80)) _s.Push(0xB7, (byte)_s.Battery, (byte)_s.Spare, (byte)(on ? 8 : 1));
            if (Is(80)) _s.Push(0xB5, (byte)(on ? 1 : 0), 0, (byte)(on ? 8 : 4));
            _troubleAt = Math.Max(_troubleAt, T);
        }

        private async Task Unplug(bool power)
        {
            Say(power ? "base station loses power" : "USB cable out");
            _plugged = false;
            if (power) _troubleAt = Math.Max(_troubleAt, T);
            _s.Unplug(power);
            if (power) _ownGain = null;
            _ownEq = null; _ownNoise = _ownSide = null; // may have been on its way
            if (Is(60)) { await Wait(_r.Next(300)); Plug(); }
        }

        private void Plug() { if (!_plugged) { Say("USB cable in"); _plugged = true; } }

        private void CloseGame(RunningProgram g)
        {
            if (_programs.Open.All(p => p.Pid != g.Pid)) return;
            Say($"game {g.Exe} closed"); _gameAt = T;
            _programs.Close(g, One([Browser, Self, null]));
        }

        private void Apps()
        {
            var key = One(["game", "chat", "music"]);
            var (s, own) = _apps[key];
            string exe = key == "game" ? AlphaExe : key == "chat" ? ChatExe : MusicExe;
            if (s == null) { Say($"{key} plays again"); _apps[key] = (_mix.Start(exe), own); return; }
            if (Is(50)) { Say($"{key} ends"); s.End(); _apps[key] = (null, own); }
            else { Say($"{key} pauses"); s.Pause(); s.IsPlaying = Is(50); }
        }

        private async Task Sleep()
        {
            bool was = _w.ConnText.Text == "Connected";
            Say("sleep"); _asleep = _asleepOnce = true;
            await Leave(() => _w.Pause("The PC is going to sleep", MainWindow.PauseReason.Sleep), stays: true);
            if (was && !_faults && !_loose && _plugged && !_tainted) GivenBack("asleep", pcOff: true);
            await Wait(_r.Next(400));
            if (Is(30)) { Say("no power while asleep"); _s.Unplug(powerLost: true); _ownEq = null; _ownGain = null; }
            Say("awake"); _asleep = false; _troubleAt = Math.Max(_troubleAt, T);
            _ = _w.ResumeAsync(100, MainWindow.PauseReason.Sleep);
        }

        private async Task OtherUser()
        {
            bool was = _w.ConnText.Text == "Connected";
            Say("another user"); _userAway = _asleepOnce = true;
            await Leave(() => _w.Pause("Another Windows user is using this PC"), stays: true);
            if (was && !_faults && !_loose && _plugged && !_tainted) GivenBack("another user", pcOff: false);
            await Wait(_r.Next(400));
            Say("back at the PC"); _userAway = false; _troubleAt = Math.Max(_troubleAt, T);
            _ = _w.ResumeAsync(100);
        }

        /// <summary>The program lets go of the base station: how long that takes, and nothing of ours stays.</summary>
        private async Task Leave(Action how, bool stays = false)
        {
            _leaving = true;
            var clock = Stopwatch.StartNew();
            how();
            if (clock.ElapsedMilliseconds > 5500) Bad($"letting go took {clock.ElapsedMilliseconds} ms ('{_now}')");
            await Ui.Idle();
            if (stays) _leaving = false;
        }

        private void GivenBack(string when, bool pcOff)
        {
            if (_w.ConnText.Text == "Connected" || _s.HeadsetOn == false) return;
            if (File.Exists(Path.Combine(AppEnv.DataDir, "before-game.json"))) return; // it had only just connected, and does it the next time
            lock (_s.Lock)
            {
                if (Leftover(_s.Now with { Noise = 2, Sidetone = 1 }) is { } left) Bad($"{when}, but {left} stays: {_s.Now}");
            }
        }

        private async Task Restart()
        {
            int how = _r.Next(3);
            if (how == 2 || _w.ConnText.Text != "Connected") _mayBeUnsaved = true;
            Say(how switch { 0 => "exit and start again", 1 => "shutdown and start again", _ => "CRASH and start again" });
            if (how == 2)
            {
                // As after a crash: the files and the base station as they are at this moment.
                if (!_unlocked.IsCompleted) { _tainted = true; await _unlocked; } // what it wanted to write down may be missing
                var files = Directory.GetFiles(AppEnv.DataDir).Where(f => !f.EndsWith("error.log")).ToDictionary(f => f, File.ReadAllBytes);
                var (now, sonar, chat, dark, drawn) = (_s.Now.Copy(), _s.Sonar, _s.ChatMix, _s.Dark, _s.Drawn);
                var levels = _apps.Values.Where(a => a.S != null).Select(a => (a.S!, a.S!.Level)).ToList();
                _s.Before = null;
                var flash = _s.Flash;
                await Leave(() => _w.ForceClose());
                await Wait(300);
                foreach (var f in Directory.GetFiles(AppEnv.DataDir)) if (!f.EndsWith("error.log") && !files.ContainsKey(f)) File.Delete(f);
                foreach (var (f, b) in files) File.WriteAllBytes(f, b);
                lock (_s.Lock) (_s.Now, _s.Sonar, _s.ChatMix, _s.Dark, _s.Drawn, _s.Flash) = (now, sonar, chat, dark, drawn, flash);
                foreach (var (s, l) in levels) s.Change(l);
                _s.Before = OnCommand;
                _ownEq = null;
            }
            else
            {
                await Leave(() => { if (how == 1) _w.EndSession(pcGoesOff: true); else _w.ForceClose(); });
                if (!_faults && !_loose && !_tainted && _plugged) GivenBack("closed", how == 1);
                if (how == 1) { _w.ForceClose(); if (Is(50)) _s.Unplug(powerLost: true); _ownEq = null; _ownGain = null; }
            }
            _troubleAt = Math.Max(_troubleAt, T);
            await Wait(_r.Next(500));
            _idle = TimeSpan.Zero;
            await Open();
        }

        private void Files()
        {
            var file = One(["settings.json", "before-game.json", "mix.json", "my-presets\\Mine.json"]);
            string path = Path.Combine(AppEnv.DataDir, file);
            if (!File.Exists(path)) return;
            Say($"{file} is locked for a moment"); _troubleAt = Math.Max(_troubleAt, T); _fileTrouble = true;
            try
            {
                var f = new FileStream(path, FileMode.Open, FileAccess.Read, Is(50) ? FileShare.None : FileShare.Read);
                _unlocked = Task.Delay(_r.Next(50, 3000)).ContinueWith(_ => f.Dispose());
            }
            catch (IOException) { }
        }
        private bool _fileTrouble;
        private Task _unlocked = Task.CompletedTask;

        private void Blind()
        {
            if (!_blind.IsCompleted || !_w.IsVisible) return;
            Say("blind test");
            _ownEq = Quiet ? _ownEq : null;
            int answers = _r.Next(0, 14), pause = One([5, 60, 300]); bool use = Is(30);
            string other = One(["Clear voices", "Airy", "No EQ"]);
            _blind = _w.Dispatcher.InvokeAsync(() => _w.BlindAsync(b =>
            {
                Ui.ShowOffScreen(b);
                var frame = new DispatcherFrame();
                b.Closed += (_, _) => frame.Continue = false;
                b.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        b.SecondBox.SelectedItem = b.SecondBox.Items.Cast<BlindChoice>().First(c => c.Name == other);
                        await b.StartAsync();
                        for (int i = 0; i < answers && b.Test is { Done: false }; i++)
                        {
                            await b.HearAsync(2); await Wait(pause);
                            b.Answer(One([0, 1, 1, 1, 2]));
                            await Wait(pause);
                        }
                        if (use && b.UseBtn.IsVisible) { Say("use this one"); _tainted = true; _ownEq = null; Click(b.UseBtn); }
                    }
                    catch (Exception e) { Bad("in the comparison: " + e); }
                    finally { Say("comparison closed"); b.Close(); frame.Continue = false; }
                });
                Dispatcher.PushFrame(frame);
            })).Task.Unwrap();
            _ = _blind.ContinueWith(t => { if (t.Exception != null) Bad("comparison: " + t.Exception.GetBaseException()); });
        }

        private void Page()
        {
            var t = One([_w.TabHeadset, _w.TabMix, _w.TabGames, _w.TabMic, _w.TabSettings]);
            Say($"page {t.Content}"); t.IsChecked = true;
            var (width, height) = One([(1180.0, 760.0), (900, 560), (820, 520), (1500, 950)]);
            if (Is(30)) (_w.Width, _w.Height) = (width, height);
        }

        // ---- Any control at all --------------------------------------------------------------------------

        private static readonly string[] NotThese = ["OutputBtn", "SoundSettingsBtn", "SettingsBtn", "InstallBtn", "DemoBtn", "ProblemBtn", "LicenceBtn", "NoticesBtn", "ImportBtn", "BlindBtn", "PickBtn", "BrowseBtn", "PopupCheck", "ExitAppBtn", "CancelImportBtn", "StartupRetryBtn", "DialRetryBtn"];

        private static IEnumerable<DependencyObject> All(DependencyObject o)
        {
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(o); i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                yield return c;
                foreach (var d in All(c)) yield return d;
            }
        }

        private static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        private void Anything()
        {
            if (!_w.IsVisible) return;
            if (_w.PopupCheck.IsChecked == true) Bad("the volume pop-up is on");
            var all = All((DependencyObject)_w.Content).OfType<Control>().Where(c => c is ButtonBase or Slider or ComboBox or ListBoxItem or TextBox && c.IsVisible && c.IsEnabled && c is not (RepeatButton or Thumb)
                && !NotThese.Contains(c.Name) && !(c is ContentControl { Content: string s } && s.Contains("sound settings"))
                && c.TemplatedParent is not (ComboBox or ScrollBar) && !(c is Slider && c != _w.PageMix.Mix && _w.PageMix.IsAncestorOf(c))).ToList(); // those set the programs' own volumes
            if (all.Count == 0) return;
            var it = One(all);
            string name = AutomationProperties.GetName(it) is { Length: > 0 } a ? a : it.Name is { Length: > 0 } x ? x : (it as ContentControl)?.Content?.ToString() ?? it.GetType().Name;
            _tainted = true; _ownEq = null; _ownNoise = _ownSide = _ownGain = null;
            if (it == _w.VolSlider) Louder(100);
            switch (it)
            {
                case Slider s:
                    double v = Is(20) ? s.Minimum : Is(20) ? s.Maximum : s.Minimum + _r.NextDouble() * (s.Maximum - s.Minimum);
                    if (UIElementAutomationPeer.CreatePeerForElement(s)?.GetPattern(PatternInterface.RangeValue) is IRangeValueProvider r) { Say($"any: {name} = {v:0.#}"); r.SetValue(v); }
                    break;
                case ComboBox c when c.Items.Count > 0: int at = _r.Next(c.Items.Count); Say($"any: {name} = item {at}"); c.SelectedIndex = at; break;
                case TextBox t when !t.IsReadOnly: string text = One(["", "warm", "x", "ä\"|<>", new string('w', 300)]); Say($"any: {name} = '{text}'"); t.Text = text; break;
                case ListBoxItem i: Say($"any: select {name}"); i.IsSelected = true; break;
                case RadioButton b: Say($"any: {name}"); b.IsChecked = true; Click(b); break;
                case ToggleButton b: Say($"any: toggle {name}"); (UIElementAutomationPeer.CreatePeerForElement(b)?.GetPattern(PatternInterface.Toggle) as IToggleProvider)?.Toggle(); Click(b); break;
                case ButtonBase b: Say($"any: press {name}"); Click(b); break;
            }
        }

        // ---- The pipe ------------------------------------------------------------------------------------

        private async Task PipeClient(CancellationToken stop)
        {
            var random = new Random(seed + 7);
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeClientStream(".", AppEnv.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(stop);
                    var read = Task.Run(async () => { var b = new byte[4096]; try { while (await pipe.ReadAsync(b, stop) > 0) { } } catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { } });
                    while (!read.IsCompleted)
                    {
                        await Task.Delay(random.Next(200, 6000), stop);
                        string line;
                        switch (random.Next(8))
                        {
                            case 0: int to = random.Next(101); Louder(to); line = $"{{\"type\":\"set\",\"percent\":{to}}}"; break;
                            case 1: int d = random.Next(-20, 6); if (d > 0) Louder(Math.Min(100, _loudest + d + 2)); line = $"{{\"type\":\"step\",\"delta\":{d}}}"; break;
                            case 2: line = "{\"type\":\"get\"}"; break;
                            case 3: line = $"{{\"type\":\"mute\",\"muted\":{(random.Next(2) == 0 ? "true" : "false")}}}"; break;
                            case 4: line = "{\"type\":\"set\",\"percent\":5000}"; break;
                            case 5: line = "nonsense \u0000 {{"; break;
                            default: line = "{\"type\":\"getHeadset\"}"; break;
                        }
                        if (line.Contains("set\"") && !line.Contains("5000") || line.Contains("step") || line.Contains("mute")) Say("pipe " + line);
                        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), stop);
                        if (random.Next(15) == 0) break; // hangs up
                    }
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException or ObjectDisposedException or UnauthorizedAccessException) { try { await Task.Delay(50, stop); } catch (OperationCanceledException) { } }
            }
        }

        // ---- Quiet again: everything where it belongs -----------------------------------------------------

        private object? Private(string field) => typeof(MainWindow).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_w);

        private async Task Settle(bool first = false)
        {
            Say("SETTLE");
            SetFaults(false);
            for (int i = 0; i < 300 && !_blind.IsCompleted; i++) await Wait(100);
            if (!_blind.IsCompleted) Bad("the comparison doesn't end");
            if (!_w.IsVisible) _w.Show();
            _gg = false; _inUse = false; _idle = TimeSpan.Zero; _locked = false; _w.SetLocked(false);
            _audio.SetDefault("sim-out"); _mix.Gone = false; _mix.Raise(MixSignal.Lost); _audio.RaiseDevicesChanged();
            foreach (var g in GamePrograms) if (_programs.Open.Any(p => p.Pid == g.Pid)) CloseGame(g);
            _programs.Show(Browser);
            foreach (var (key, exe) in new[] { ("game", AlphaExe), ("chat", ChatExe), ("music", MusicExe) }) if (_apps[key].S == null) _apps[key] = (_mix.Start(exe), _apps[key].Own);
            Plug();
            SwitchHeadset(true);
            await Wait(500);
            // Whoever sees that nothing can be written unplugs and replugs, as the message says.
            for (int tries = 0; ; tries++)
            {
                for (int i = 0; i < 200 && !(_w.ConnText.Text == "Connected" && _w.VolSlider.IsEnabled); i++) { if (i % 20 == 10) await _w.PollBatteryAsync(); await Wait(100); }
                if (_w.VolSlider.IsEnabled || tries == 3) break;
                Say("replug"); _s.Unplug(false); await Wait(1000);
            }
            if (_w.ConnText.Text != "Connected" || !_w.VolSlider.IsEnabled) { Bad($"doesn't connect: '{_w.ConnText.Text}', {Notes()}"); Story(60); return; }
            await _w.PollBatteryAsync();
            await Wait(3000);
            await _w.PollBatteryAsync(); // the next one of every 20 seconds
            string? wrong = null;
            for (int i = 0; i < 80; i++)
            {
                if (_w.CompareBtn is { IsEnabled: true, Content: "Back to your EQ" }) { Say("compare off"); Click(_w.CompareBtn); }
                wrong = Disagree();
                if (wrong == null) break;
                if (i % 20 == 19) await _w.PollBatteryAsync();
                await Wait(150);
            }
            if (wrong != null) { Bad("after settling: " + wrong); Bad("  state: " + State()); }
            _w.MoveMix(0);
            string? levels = null;
            for (int i = 0; i < 60; i++) { levels = Levels(); if (levels == null) break; await Wait(100); }
            if (levels != null) { Bad("levels after settling: " + levels); Bad("  state: " + State()); foreach (var (k, v) in _apps.ToList()) { v.S?.Change(v.Own); } }
            while (_s.Wrong.TryDequeue(out var no)) Bad(no);
            ReadLog();
            // Every now and then wait for the flash.
            if (Is(first ? 0 : 15))
            {
                Say("waiting for the save");
                await Wait(36_000);
                lock (_s.Lock) if (!_mayBeUnsaved && ToKeep(_s.Now) != ToKeep(_s.Flash)) Bad($"not saved:\n      now   {_s.Now}\n      flash {_s.Flash}");
            }
            lock (_s.Lock)
            {
                if (_ownEq == null && Leftover(_s.Now) == null) _ownEq = ((byte[])_s.Now.Eq.Clone(), _s.Now.Slot);
                (_ownNoise, _ownSide, _ownGain) = (_s.Now.Noise, _s.Now.Sidetone, _s.Now.Gain);
                if (T - _askedAt > 3000) _loudest = VolumeBridge.RawToPercent(_s.Now.Volume);
                if (_loose || _tainted || Is(30)) BringBack();
            }
            await Wait(3000);
        }

        /// <summary>Whatever was chosen in the round, the next one starts with something of the user's own.</summary>
        private void BringBack()
        {
            (_s.Now.Noise, _s.Now.Sidetone, _s.Now.Slot) = (2, 1, 4);
            _s.Now.Eq = [24, 23, 21, 20, 19, 20, 22, 23, 22, 27];
            _ownEq = (_s.Now.Eq, 4); (_ownNoise, _ownSide) = (2, 1);
            _s.Flash = _s.Now.Copy(); _menu.Clear();
            _s.Push(0x2E, 4); _s.Push(0xBD, 2); _s.Push(0x39, 1);
        }

        /// <summary>What was changed on the headset or the base station itself isn't BaseDeck's to save.</summary>
        private readonly HashSet<string> _menu = [];
        private string ToKeep(ChanceStation.Held h) => (h with { Slot = _menu.Contains("slot") ? 4 : h.Slot, Noise = _menu.Contains("noise") ? 2 : h.Noise, Sidetone = _menu.Contains("side") ? 1 : h.Sidetone }).Kept;

        private string Notes() => string.Join(" | ", new[] { "connection", "gg", "dial", "game", "made", "voice", "mix", "write", "model", "others", "screen", "games", "presets", "blind", "keep", "sound", "import", "settings", "preset" }
            .Where(_w.Notices.IsShown).Select(k => $"{k}: {_w.Notices.TextOf(k)}"));

        private string State() => $"{_s.Now}; dial {_s.ChatMix}/{_s.Sonar} dark {_s.Dark}/{_s.Drawn}; window: {string.Join(' ', Shown)} noise {(_w.NcAnc.IsChecked == true ? 2 : _w.NcTr.IsChecked == true ? 1 : 0)} '{_w.PresetTitle.Text}' conn '{_w.ConnText.Text}' vol {_w.VolSlider.Value} mix {_w.MixPosition}; notes {Notes()}; tray '{_w.TrayText().Replace("\n", " / ")}'; "
            + $"session {System.Text.Json.JsonSerializer.Serialize(Private("_session"))} compare {Private("_comparing")} blind {Private("_blindTest")} before {System.Text.Json.JsonSerializer.Serialize(((AppSettings)Private("_settings")!).EqBeforeBlindTest)} own expected {(_ownEq is { } e ? string.Join(' ', e.Eq) + "/" + e.Slot : "?")}";

        private string? Levels()
        {
            foreach (var (key, (s, own)) in _apps) if (s != null && Math.Abs(s.Level - own) > 0.011) return $"{key} {s.Level:0.000} instead of {own:0.000} (written {string.Join(' ', s.Written.TakeLast(8).Select(x => x.ToString("0.00")))})";
            return null;
        }

        private string? Disagree()
        {
            var set = (AppSettings)Private("_settings")!;
            lock (_s.Lock)
            {
                var n = _s.Now;
                var slots = new[] { _w.SmFlat, _w.SmBass, _w.SmFocus, _w.SmSmiley, _w.SmCustom };
                if (!_loose && !_tainted && Leftover(n) is { } left) return "left behind: " + left;
                if (_ownEq is { } own && !_tainted && !_loose && !(own.Eq.SequenceEqual(n.Eq) && own.Slot == n.Slot)) return "the user's EQ is gone";
                if (!_loose && !_tainted && _ownNoise is int on && on != n.Noise) return $"noise control {n.Noise}, the user's is {on}";
                if (!_loose && !_tainted && _ownSide is int os && os != n.Sidetone) return $"sidetone {n.Sidetone}, the user's is {os}";
                if (!Shown.SequenceEqual(n.Eq)) return "the window shows another EQ";
                if (n.Slot <= 4 && slots[n.Slot].IsChecked != true) return $"the window shows another sound mode than {n.Slot}";
                if (new[] { _w.NcOff, _w.NcTr, _w.NcAnc }[n.Noise].IsChecked != true) return $"the window shows another noise control than {n.Noise}";
                if (new[] { _w.St0, _w.St1, _w.St2, _w.St3 }[n.Sidetone].IsChecked != true) return $"the window shows another sidetone than {n.Sidetone}";
                if ((n.Gain == 2 ? _w.GainHigh : _w.GainLow).IsChecked != true) return $"the window shows another gain than {n.Gain}";
                if (_w.VolSlider.Value != VolumeBridge.RawToPercent(n.Volume)) return $"the window shows volume {_w.VolSlider.Value}, it is {VolumeBridge.RawToPercent(n.Volume)}";
                if (_w.LedSlider.Value != n.MicLed) return $"the window shows light {_w.LedSlider.Value}, it is {n.MicLed}";
                if (_w.AutoOffSlider.Value != n.AutoOff) return $"the window shows auto-off {_w.AutoOffSlider.Value}, it is {n.AutoOff}";
                if (_w.TrSlider.Value != n.Transparency) return $"the window shows transparency {_w.TrSlider.Value}, it is {n.Transparency}";
                if (Math.Abs(MicLevel.Combine(n.MicVolume, _audio.Input!.Level ?? 1) - _w.MicSlider.Value) > 1) return $"the window shows microphone {_w.MicSlider.Value}, it is {n.MicVolume}";
                if (_s.Drawn) return "the screen still shows the computer's picture";
                if (set.MixDial ? !(_s.Sonar && _s.ChatMix) : set.Dial == "volume" && (_s.Sonar || _s.ChatMix)) return $"the dial is {_s.ChatMix}/{_s.Sonar} with MixDial {set.MixDial}, Dial {set.Dial}";
                if (!set.MixDial && !(_s.Sonar == _s.ChatMix)) return "the dial is half set";
                if (new[] { "game", "write", "connection", "gg", "screen", "model", "mix" }.FirstOrDefault(Shows) is { } note) return $"still says {note}: {_w.Notices.TextOf(note)}";
                if (_w.TrayText().Contains("Profile")) return "tray: " + _w.TrayText();
                if (File.Exists(Path.Combine(AppEnv.DataDir, "before-game.json"))) return "before-game.json is still there: " + File.ReadAllText(Path.Combine(AppEnv.DataDir, "before-game.json"));
                if (set.EqBeforeBlindTest != null) return "a comparison is still to be cleared away";
                if (!_w.TrayText().Contains($"{_w.VolSlider.Value}%") && !_w.TrayText().Contains("Muted")) return "tray without the volume: " + _w.TrayText();
            }
            return null;
        }

        private readonly HashSet<string> _known = [];
        private void ReadLog()
        {
            if (!File.Exists(ErrorLog.FilePath)) return;
            string text;
            try { text = File.ReadAllText(ErrorLog.FilePath); File.Delete(ErrorLog.FilePath); } catch (IOException) { return; }
            foreach (var entry in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                string line = entry[(entry.IndexOf(']') + 1)..].Trim();
                bool expected = _faults && (line.Contains("The device is not connected") || line.Contains("unexpected layout") || line.Contains("OperationCanceled") || line.Contains("didn't answer") || line.Contains("in time") || line.Contains("made no sense") || line.Contains("Settings are read-only"))
                    || (line.Contains("being used by another process") || line.Contains("Access to the path")) && _fileTrouble || line.Contains("The device is not connected") || line.Contains("No base station") || line.Contains("hasn't answered yet"); // pulled out halfway
                string key = line.Split('\n')[0];
                if (!expected && _known.Add(key.Length > 120 ? key[..120] : key)) { Bad("error.log: " + (line.Length > 900 ? line[..900] : line)); }
            }
        }
    }
}

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BaseDeck.Audio;
using BaseDeck.Device;

namespace BaseDeck.UI;

// Game/chat mix through Windows' own volume for each program. The slider on the page, the one in the tray pop-up and the
// headset's dial all move the same mix. Nothing is watched or changed until the page is opened or the mix is moved.
public partial class MainWindow
{
    private Mixer? _mixer;
    private MixState? _mixState;
    private MixOutput _mixOutput;
    private int _mix;               // -100 game … 0 … 100 chat; always starts in the middle
    private bool _mixLookPlanned;

    private NovaProDevice? _mixDialOn;  // the base station whose dial moves the mix because of us
    private NovaProDevice? _mixDialSent; // the one that was told to, whether or not it said it worked: it is to be given back
    private bool _mixDialBusy, _mixDialFailed;
    private int? _mixDialAt;            // the last position the dial gave
    private readonly DispatcherTimer _mixGgWatch = new() { Interval = TimeSpan.FromSeconds(5) };

    private static string MixJournalFile => MixJournal.FileIn(AppEnv.DataDir);

    private void StartMix()
    {
        PageMix.Moved += MoveMix;
        PageMix.PutBack += () => { MoveMix(0); _mixer?.PutAllBack(); };
        PageMix.LevelChosen += (key, level) => _mixer?.SetLevel(key, level);
        PageMix.SideChosen += (key, side) =>
        {
            (_settings.MixSides ??= [])[key] = side.ToString().ToLowerInvariant();
            _settings.Save();
            _mixer?.SetSide(key, side);
        };
        PageMix.DialChosen += on => _ = ChooseMixDialAsync(on);
        PageMix.DialRetryRequested += () => _ = ChooseMixDialAsync(true);
        PageMix.SoundSettings += OpenSoundSettings;
        PageMix.IsVisibleChanged += (_, _) => WatchMixPage();
        StateChanged += OnMixWindowState;
        _services.Audio.DevicesChanged += LookForMixOutputSoon;
        _services.Audio.DefaultOutputChanged += OnMixDefaultChanged;
        _mixGgWatch.Tick += async (_, _) => await CheckGgAsync();
        // Left behind by a crash or by programs that were closed while turned down: those levels are still to be put back.
        if (File.Exists(MixJournalFile)) StartMixer();
        ShowMixDial();
    }

    private void StopMix()
    {
        _mixGgWatch.Stop();
        StateChanged -= OnMixWindowState;
        _services.Audio.DevicesChanged -= LookForMixOutputSoon;
        _services.Audio.DefaultOutputChanged -= OnMixDefaultChanged;
        _mixer?.Dispose();
        _mixer = null;
    }

    private Mixer StartMixer()
    {
        if (_mixer != null) return _mixer;
        var sides = new Dictionary<string, MixSide>();
        foreach (var (key, name) in _settings.MixSides ?? [])
            if (Enum.TryParse<MixSide>(name, ignoreCase: true, out var side) && Enum.IsDefined(side)) sides[key] = side;
        var m = _mixer = new Mixer(_services.Mix, MixJournalFile, sides);
        m.Changed += s => Dispatcher.BeginInvoke(() => OnMixState(m, s));
        LookForMixOutput();
        return m;
    }

    private void OnMixState(Mixer m, MixState s)
    {
        if (_exiting || _mixer != m) return;
        if (s.Problem != null)
            Notices.Show("mix", NoticeKind.Error, $"Can't apply the game/chat mix because saving the original app volumes failed ({s.Problem}).", ("OK", () => Notices.Remove("mix")));
        else Notices.Remove("mix");
        if (s.Seq < m.Seq) return; // from before the last thing the user did; another one is coming
        _mixState = s;
        PageMix.Show(s, _mixOutput);
    }

    /// <summary>From the page, the tray pop-up or the dial.</summary>
    internal void MoveMix(int position)
    {
        if (_exiting) return;
        if (position != 0) StartMixer();
        if (position != _mix)
        {
            _mix = position;
            _mixer?.Move(position);
        }
        PageMix.ShowPosition(position);
        MixNote.Text = MixText;
        MixNote.Visibility = position != 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowTrayText();
        if (!_settings.MixUsed && position != 0)
        {
            _settings.MixUsed = true;
            _settings.Save();
        }
        if (_flyout != null) RefreshFlyout();
        UpdateExitButton();
    }
    internal int MixPosition => _mix;

    /// <summary>Why something is quiet: a mix from last night is easily forgotten.</summary>
    private string MixText => _mix > 0 ? "Mix: games and music turned down" : _mix < 0 ? "Mix: chat turned down" : "";
    internal bool MixRuns => _mixer != null;

    private void OnMixWindowState(object? sender, EventArgs e) => WatchMixPage();

    private void WatchMixPage()
    {
        if (_exiting) return;
        bool visible = PageMix.IsVisible && WindowState != WindowState.Minimized;
        if (visible) StartMixer();
        _mixer?.Show(visible);
        if (visible) PageMix.Show(_mixState, _mixOutput);
    }

    // ---- Which output is the headset ---------------------------------------------------------------

    private void OnMixDefaultChanged(string? id) => LookForMixOutputSoon();

    /// <summary>Windows reports several changes at once, on a thread of its own.</summary>
    private void LookForMixOutputSoon() => Dispatcher.BeginInvoke(async () =>
    {
        if (_exiting || _mixer == null || _mixLookPlanned) return;
        _mixLookPlanned = true;
        await Task.Delay(300);
        _mixLookPlanned = false;
        if (!_exiting) LookForMixOutput();
    });

    private void LookForMixOutput()
    {
        if (_mixer == null) return;
        try
        {
            using var output = _services.Audio.FindHeadsetOutput(_shownModel?.Id);
            _mixOutput = output == null ? MixOutput.None : _services.Audio.IsDefaultOutput(output.Id) ? MixOutput.Default : MixOutput.NotDefault;
            _mixer.SetOutput(output?.Id);
        }
        catch (Exception e)
        {
            App.Log(e);
            _mixOutput = MixOutput.None;
            _mixer.SetOutput(null);
        }
        PageMix.Show(_mixState, _mixOutput);
    }

    private void OpenSoundSettings()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            App.Log(e);
            Notices.Show("sound", NoticeKind.Error, "Couldn't open Windows sound settings. Open Settings > System > Sound manually.", ("OK", () => Notices.Remove("sound")));
        }
    }

    // ---- The headset's dial --------------------------------------------------------------------------

    /// <summary>The user wants it, the base station can be written to, and GG doesn't need the dial for itself.</summary>
    private bool WantsMixDial => _settings.MixDial && _dev is { ReadOnlyReason: null } && _ggRunning != true;

    internal async Task ChooseMixDialAsync(bool on)
    {
        _settings.MixDial = on;
        _settings.Save();
        if (on) AskDial(false); // this is the answer
        _mixDialFailed = false;
        if (!on) EndDialMix();
        await ApplyMixDialAsync();
    }

    /// <summary>Make the dial what it should be, one change at a time and until it is what was asked for last.</summary>
    private async Task ApplyMixDialAsync()
    {
        if (_mixDialBusy) return;
        _mixDialBusy = true;
        try
        {
            while (!_exiting && _dev is { ReadOnlyReason: null } dev && (WantsMixDial ? _mixDialOn != dev : _mixDialSent == dev))
            {
                bool on = WantsMixDial;
                ShowMixDial();
                int? knew = _mixDialAt;
                if (on) _mixDialSent = dev; else EndDialMix();
                bool done = await RunDevice(d => d.SetDialAsync(on), save: false);
                if (_exiting || _dev != dev) return;
                if (_mixDialSent != dev) continue; // meanwhile the dial was given to something else
                if (_mixDialFailed = !done) break;
                _mixDialOn = _mixDialSent = on ? dev : null;
                if (!on) EndDialMix(); // again: it may have moved just then
                ShowDial(on ? null : false);
                // The dial has a position of its own: start from there. After sleep that is where it was, unless someone
                // has turned it, and then a mix set on screen stays.
                if (on && await dev.ReadChatMixAsync() is { } at && _mixDialAt == knew && _mixDialOn == dev) MixDialMoved(at.Game, at.Chat);
            }
        }
        catch (Exception e) { LogUnlessGone(e); }
        finally
        {
            _mixDialBusy = false;
            ShowMixDial();
        }
    }

    private void OnMixDial(byte[] r) { if (r.Length > 3 && MixDialMoved(r[2], r[3])) ScreenSaw(r[1]); }

    /// <summary>The dial can waver by one step without being touched; the middle and the ends always count.</summary>
    /// <returns>False if nobody turned it.</returns>
    private bool MixDialMoved(int game, int chat)
    {
        if (MixCore.PositionOf(game, chat) is not int p || p == _mixDialAt) return false;
        if (_mixDialAt is int last && Math.Abs(p - last) <= 1 && p is not (0 or 100 or -100)) return false;
        _mixDialAt = p;
        MoveMix(p);
        return true;
    }

    /// <summary>The dial does something else from now on, so a mix made with it couldn't be turned back there. One set on screen stays.</summary>
    private void EndDialMix()
    {
        if (_mix != 0 && _mixDialAt == _mix) MoveMix(0);
        _mixDialAt = null;
    }

    /// <summary>The dial was given to something else: the volume, GG, or what the headset had before BaseDeck.</summary>
    private void ForgetMixDial()
    {
        _settings.MixDial = false;
        _mixDialOn = _mixDialSent = null;
        EndDialMix();
        ShowMixDial();
    }

    /// <summary>Before letting go of the base station: check whether the dial must be returned to volume mode.</summary>
    private bool TakeMixDialForTeardown(NovaProDevice dev)
    {
        if (_mixDialSent != dev) return false;
        _screen.MayHaveRedrawn(); // it may show what the dial does
        _mixDialOn = _mixDialSent = null;
        return true;
    }

    private void ShowMixDial()
    {
        bool ours = _mixDialOn != null && _mixDialOn == _dev;
        // GG takes the dial for itself soon after it starts, so notice that quickly; only while there is something to give back.
        bool watch = _mixDialSent != null && _mixDialSent == _dev;
        if (_mixGgWatch.IsEnabled != watch) { if (watch) _mixGgWatch.Start(); else _mixGgWatch.Stop(); }
        bool readOnly = _dev?.ReadOnlyReason != null && _hs.Station;
        bool canRetry = _mixDialFailed && _settings.MixDial && _dev is { ReadOnlyReason: null } && _ggRunning != true;
        PageMix.ShowDial(_settings.MixDial, canChange: !readOnly && _shownModel == null || _settings.MixDial,
            _shownModel is { } model ? $"The {model.Name}'s dial isn't changed because BaseDeck only reads this headset. The slider above still works."
            : !_settings.MixDial ? null
            : _dev == null ? "Waiting for the base station."
            : readOnly ? "BaseDeck only reads from this base station, so the dial isn't changed."
            : _ggRunning == true ? "SteelSeries GG is running, so the dial is left to GG. The slider above still works."
            : _mixDialFailed ? "The base station didn't apply the dial change."
            : ours ? "On. If turning the dial changes volume instead, press it once to switch to mix."
            : "Setting up the dial…",
            canRetry: canRetry);
        DialNote.Text = ours ? "The dial controls BaseDeck's mix on the Mix page. Choose an option above to switch it back."
            : _ggRunning == false && _dev != null && DialMix.IsChecked == true ? "SteelSeries GG isn't running, so ChatMix mode does nothing right now. Switch to Volume, or use the dial for BaseDeck's mix on the Mix page."
            : "Controls what the headset dial adjusts. Game/chat mix here is for SteelSeries Sonar; BaseDeck's own mix is on the Mix page.";
        UpdateExitButton();
    }
}

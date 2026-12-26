using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BaseDeck.Device;
using BaseDeck.Eq;
using BaseDeck.Games;
using BaseDeck.Presets;

namespace BaseDeck.UI;

// Profiles that switch with the game. A game's sound is only played, never saved in the base station: while one plays,
// saving waits, and how the headset was set before is in a file, so it comes back whatever happens.
public partial class MainWindow
{
    private GameSwitch _games = new(GameTimes.Default);
    private IPrograms? _programs;
    private readonly DispatcherTimer _gameTimer = new();
    private GameSession? _session;     // what was there before; null while nothing was changed for a game
    private GameProfile? _playing;     // the profile the headset was last set for
    private string? _eqPlaying;        // the profile's sound that was sent in this connection
    private bool _gameBusy, _gameAgain;
    private int _gameFailures;         // in a row: after three, wait for something to change
    private bool _keptAfterGame;       // what was changed by hand is the user's own now
    private bool _picking;
    private bool _headsetSettled;      // on for long enough to say how it is set
    private object? _headsetOnSince;

    /// <summary>The base station plays a game's EQ, or one made during a game: the user's own is in the session.</summary>
    private bool GameHasEq => _session?.Eq != null;
    /// <summary>The headset has something of a game's that must not get into the base station's flash.</summary>
    private bool GameHolds => _session is { } s && (s.Eq != null || (_headsetOn && (s.Noise is { Before: not null, ByHand: false } || s.Sidetone is { Before: not null, ByHand: false })));

    private int SlotNow => _comparing ? StationProtocol.CustomSlot : _soundSlot ?? StationProtocol.CustomSlot;

    private static string ShortName(GameProfile g) => g.Name.Length > 32 ? g.Name[..31].TrimEnd() + "…" : g.Name;

    // ---- Start and stop, and which game is on ------------------------------------------------------

    private void StartGames()
    {
        _games = new(_services.GameTimes);
        _session = GameSession.Load(); // it ended in the middle of a game; put right once the base station is there
        _programs = _services.Programs();
        _programs.FrontChanged += () => Dispatcher.BeginInvoke(() =>
        {
            LookAtGames();
            // The window that was announced may take another moment to be in front: look once more.
            if (_gameTimer.IsEnabled || _exiting) return;
            _gameTimer.Interval = _services.GameTimes.Settle;
            _gameTimer.Start();
        });
        _gameTimer.Tick += (_, _) => LookAtGames();
        PageShown += ShowGame;
        PageGames.PickRequested += async () => await PickGameAsync();
        PageGames.BrowseRequested += BrowseGame;
        PageGames.Edited += _ => GamesChanged(rebuild: false);
        PageGames.RemoveRequested += RemoveGame;
        PageGames.IconOf = _programs.Icon;
        PresetsForGames();
        ShowOffer(); // from the last time
        WatchGames();
    }

    private void StopGames()
    {
        _gameTimer.Stop();
        OfferMade(); // the next time BaseDeck starts
        _programs?.Dispose();
    }

    /// <summary>Without a game there is nothing to look for, so nothing runs.</summary>
    private void WatchGames()
    {
        _programs?.Watch(_settings.Games.Any(g => g.On));
        LookAtGames();
    }

    private void LookAtGames()
    {
        _gameTimer.Stop();
        if (_exiting || _programs == null) return;
        if (!_settings.Games.Any(g => g.On) && _games.Active == null) return;
        var (active, playing) = (_games.Active, _games.Playing);
        if (_games.Step(Clock, _programs.InFront(), _programs.IsRunning, _settings.Games) is { } next)
        {
            _gameTimer.Interval = next + TimeSpan.FromMilliseconds(20);
            _gameTimer.Start();
        }
        if (_games is { Active: { } g, Program: { } p } && GameMatch.Learn(g, p)) _settings.Save();
        if (_games.Playing != playing) StartSync();
        else if (_games.Active != active) ShowGame();
    }

    internal List<GameProfile> Games => _settings.Games; // for the tests

    internal void PauseGame(bool pause)
    {
        if (_games.Active == null || _games.Paused == pause) return;
        _games.Paused = pause;
        StartSync();
    }

    private void StartSync()
    {
        _gameFailures = 0;
        _ = SyncGameAsync();
        ShowGame();
    }

    // ---- Setting the headset, and setting it back --------------------------------------------------

    /// <summary>Bring the headset to what it should have now. One at a time, and always finish with the newest.</summary>
    private async Task SyncGameAsync()
    {
        if (_exiting || _blindTest || _settings.EqBeforeBlindTest?.Gains != null) return; // it starts again once the comparison is cleared away
        if (_gameBusy) { _gameAgain = true; return; }
        _gameBusy = true;
        try
        {
            do { _gameAgain = false; await SyncOnceAsync(); } while (_gameAgain && !_exiting);
        }
        catch (Exception e) { LogUnlessGone(e); }
        finally { _gameBusy = false; }
        if (_exiting) return;
        EqChangedInGame();
        ShowGame();
    }

    private async Task SyncOnceAsync()
    {
        var want = _games.Playing;
        if (want != _playing) OfferMade();
        if (want != null && want != _playing && _session is { } before)
        {
            // Straight from one game to the next: what was changed by hand in the headset is the user's own from here on.
            _keptAfterGame = false;
            if (before.Live) before.ByHand = false; // unplugged, it is still what the base station plays, and tells that later
            before.Hand = null;
            _eqPlaying = null; // also when both have the same preset: it may have been changed
            if (before.Noise.ByHand) before.Noise.Clear();
            if (before.Sidetone.ByHand) before.Sidetone.Clear();
        }
        if (_session == null) _keptAfterGame = false;
        _playing = want;
        if (want == null && _session == null) return;
        if (_dev is not { ReadOnlyReason: null } dev || !_hs.Station)
        {
            if (want == null && _session is { Eq: { } own, OwnHistory: not null }) ShowOwn(own); // on the screen; the base station follows when it is back
            return;
        }
        if (_gameFailures >= 3) return;
        if (_session?.ProductId != dev.ProductId) _session = new() { ProductId = dev.ProductId }; // a file from another base station says nothing about this one

        bool ok = await SyncEqAsync(want);
        if (ok && _headsetOn && _headsetSettled && _session is { } s)
        {
            await ByHandSentAsync();
            ok = await SyncHeldAsync(s, s.Noise, (int?)want?.Noise, (int?)_hs.Noise, SetNoiseForGameAsync);
            await ByHandSentAsync();
            ok = ok && await SyncHeldAsync(s, s.Sidetone, want?.Sidetone, _hs.Sidetone, SetSidetoneForGameAsync);
        }
        _gameFailures = ok ? 0 : _gameFailures + 1;
        if (_session is { Empty: true } done)
        {
            done.Save();
            if (done.SavedMeanwhile) _saves.Changed(Clock);
            done.SavedMeanwhile = false;
            if (want == null) _session = null;
        }
        RestartSaveTimer(); // what the user changed meanwhile can be saved now
    }

    private async Task<bool> SyncEqAsync(GameProfile? want)
    {
        if (GameSound.Of(want, _presets) is { } sound)
        {
            if (_eqPlaying == sound.Key || !SoundKnown) return true; // not known yet: nothing could be put back. The next reading comes here again.
            var curve = sound.Preset is { } preset ? (await Task.Run(() => preset.HardwareGains)).Select(HardwareEq.Quantize).ToArray() : null;
            if (_exiting || !SoundKnown || _session is not { } s) return true;
            s.Eq ??= Own();
            // The base station was unplugged for a moment: go on with what the user had made of the profile.
            var hand = !s.Live && s.ByHand ? s.Hand : null;
            if (s.OwnHistory == null || hand == null)
            {
                s.OwnHistory ??= _history;
                _history = new(); // undo during a game goes back to the profile, not to before the game or into another one
            }
            s.Hand = null;
            s.ByHand = hand != null;
            s.SlotSet = sound.Slot;
            s.CurveSet = curve;
            var own = OwnMoment(s.Eq);
            var (eq, slot) = hand ?? (curve != null ? new EqMoment(curve, sound.Preset, sound.Name) : own, sound.Slot);
            bool write = s.CurveWritten || curve != null || hand != null;
            s.CurveWritten = write;
            s.Live = s.Sending = true;
            s.Save(); // before anything is sent
            if (!await PutEqAsync(eq, slot, write)) return false;
            if (_session != s || !s.Live) return true; // unplugged or asleep since: begin again when it is back
            if (curve == null && hand == null) s.CurveWritten = false;
            s.Sending = false;
            s.Save();
            _eqPlaying = sound.Key;
            return true;
        }
        if (_session is { Eq: { } old } session)
        {
            if (!SoundKnown) return true;
            // After a crash or without power: the base station may have its saved EQ back, or something newer from elsewhere. That stays.
            bool ours = session.Live || session.ByHand || session.Sending || old.Unsaved || (session.CurveSet is { } c ? _gains.SequenceEqual(c) : _soundSlot == session.SlotSet);
            if (ours)
            {
                session.Sending = true;
                session.Save();
                UseOwnHistory();
                if (!await PutEqAsync(OwnMoment(old), old.Slot, session.CurveWritten)) return false;
                if (old.Unsaved || _soundSlot != old.Slot || !_gains.SequenceEqual(old.Gains)) _saves.Changed(Clock); // also when the user was quicker
            }
            session.Eq = null;
            session.CurveWritten = session.ByHand = session.Sending = false;
            session.Save();
            _eqPlaying = null;
        }
        return true;
    }

    private bool SoundKnown => _eqShown && _soundSlot != null;

    /// <summary>The user's own EQ, as it is on the screen and in the base station.</summary>
    private GameSession.OwnEq Own()
    {
        // A preset that was chosen a moment ago may still be on its way to the sliders.
        var gains = _current is { } p && PresetTitle.Text == p.Name ? p.HardwareGains.Select(HardwareEq.Quantize).ToArray() : (double[])_gains.Clone();
        return new()
        {
            Slot = _comparing ? StationProtocol.CustomSlot : _soundSlot ?? StationProtocol.CustomSlot,
            Gains = gains, Preset = _current?.Key, Title = PresetTitle.Text,
            Unsaved = _saves.Pending || _eqDebounce.IsEnabled || _applyingEq || !gains.SequenceEqual(_gains),
        };
    }

    private EqMoment OwnMoment(GameSession.OwnEq own) => new(own.Gains, own.Preset == null ? null : _presets.FirstOrDefault(p => p.Key == own.Preset), own.Title);

    private void UseOwnHistory()
    {
        if (_session is not { OwnHistory: { } own }) return;
        _history = own;
        _session.OwnHistory = null;
        ShowHistory();
    }

    private void ShowOwn(GameSession.OwnEq own)
    {
        UseOwnHistory();
        ShowMoment(OwnMoment(own));
    }

    /// <summary>Show and play a curve and a sound mode, without saving. Something chosen by hand meanwhile wins.</summary>
    private async Task<bool> PutEqAsync(EqMoment eq, int slot, bool writeCurve)
    {
        while (_applyingEq && !_exiting) await Task.Delay(20);
        _eqDebounce.Stop();
        _eqChangedMeanwhile = _comparing = false;
        int choice = ++_soundChoice;
        ShowMoment(eq);
        ShowHistory();
        if (writeCurve && !await ApplyEqAsync()) return false;
        if (choice != _soundChoice || (writeCurve && slot == StationProtocol.CustomSlot)) return true;
        if (!await RunDevice(d => d.SelectEqPresetAsync(slot), save: false)) return false;
        if (choice == _soundChoice) ShowSoundMode(slot);
        return true;
    }

    /// <summary>Noise control and sidetone: set what the profile wants, or put back what was there, unless it was changed by hand.</summary>
    private static async Task<bool> SyncHeldAsync(GameSession s, GameSession.Held h, int? want, int? now, Func<int, Task<bool>> write)
    {
        if (want is int w)
        {
            if ((h.ByHand ? h.Set : h.Sent) == w || now is not int was) return true;
            h.Before ??= was;
            h.Set = w;
            h.ByHand = false;
            s.Save();
            if (w != was && !await write(w)) return false;
            h.Sent = w;
            return true;
        }
        if (h.Before is not int own || now == null) return true; // not known yet: the next reading comes here again
        if (!h.ByHand && own != now && (h.Sent != null || now == h.Set) && !await write(own)) return false;
        h.Clear();
        s.Save();
        return true;
    }

    /// <summary>What was clicked a moment ago is the user's own, and must neither be missed nor overtake what is set for the game.</summary>
    private async Task ByHandSentAsync() { while (_settingByHand > 0 && !_exiting) await Task.Delay(20); }
    private int _settingByHand;

    private Task<bool> SetNoiseForGameAsync(int value)
    {
        var mode = (NoiseMode)value;
        Check(NoiseButton(mode));
        UpdateTransparencyEnabled();
        return RunDevice(async d => { await d.SetNoiseModeAsync(mode); _hs.Noise = mode; PublishHeadset(); }, save: false);
    }

    private Task<bool> SetSidetoneForGameAsync(int level)
    {
        Check(SidetoneButtons[level]);
        return RunDevice(async d => { await d.SetSidetoneAsync(level); _hs.Sidetone = level; PublishHeadset(); }, save: false);
    }

    private void Check(RadioButton button)
    {
        bool was = _loading;
        _loading = true;
        button.IsChecked = true;
        _loading = was;
    }

    // ---- What can come in between ------------------------------------------------------------------

    /// <summary>Its settings read as zero for a moment after it links, and what it was set to before may be gone.</summary>
    private async void HeadsetOnInGame(bool on)
    {
        _headsetSettled = on && _connecting && !_settingsPending; // then its settings were just read
        var since = _headsetOnSince = new object();
        if (_session is { } s) s.Noise.Sent = s.Sidetone.Sent = null;
        if (!on || _headsetSettled) return;
        do
        {
            await Task.Delay(2300);
            if (_exiting || since != _headsetOnSince) return;
            if (_games.Active != null || _session != null) await RefreshStateAsync();
            if (_exiting || since != _headsetOnSince) return;
        } while (_settingsPending);
        _headsetSettled = true;
        _ = SyncGameAsync();
    }

    private void GameUnplugged()
    {
        _gameFailures = 0;
        _eqPlaying = null;
        _headsetSettled = false;
        _headsetOnSince = null;
        if (_session is { } s)
        {
            if (s is { Live: true, ByHand: true }) s.Hand = (Moment, SlotNow);
            s.Live = false;
            s.Noise.Sent = s.Sidetone.Sent = null;
        }
        ShowGame();
    }

    /// <summary>The sound may have been changed by hand, here or on the base station. That is left alone.</summary>
    private void EqChangedInGame()
    {
        if (_gameBusy || _comparing || _eqPlaying == null || _session is not { Live: true, Eq: { } own } s) return;
        bool byHand = _soundSlot != s.SlotSet || (s.CurveSet is { } c && !_gains.SequenceEqual(c));
        bool written = s.CurveWritten || !_gains.SequenceEqual(own.Gains), saved = false, askAgain = false;
        if (byHand && SlotNow == StationProtocol.CustomSlot && GameSound.Of(_playing, _presets)?.Preset is { } p && p.HardwareGains.Select(HardwareEq.Quantize).SequenceEqual(_gains))
        {
            // The game's own preset was changed and saved: this is the profile now.
            (s.SlotSet, s.CurveSet) = (StationProtocol.CustomSlot, (double[])_gains.Clone());
            (byHand, saved) = (false, true);
        }
        if (byHand && _keptAfterGame && (SlotNow != own.Slot || !_gains.SequenceEqual(own.Gains))) { _keptAfterGame = false; askAgain = true; } // changed again since
        if (byHand == s.ByHand && written == s.CurveWritten && !saved && !askAgain && !s.Sending) return;
        if (!byHand) _keptAfterGame = false;
        s.ByHand = byHand;
        s.CurveWritten = written;
        s.Sending = false;
        s.Save();
        ShowGame();
    }

    /// <summary>A curve made by hand in a game is about to go out. Whose it is can only be told when it is there.</summary>
    private void SendingInGame()
    {
        if (_gameBusy || _session is not { Live: true, Eq: not null, ByHand: false, Sending: false } s) return;
        s.Sending = true;
        s.Save();
    }

    private void SetByHandInGame(GameSession.Held? h, int value)
    {
        if (h?.Before == null || h.ByHand == (value != h.Set)) return;
        h.ByHand = !h.ByHand;
        _session?.Save();
        ShowGame();
    }

    private void SavedInGame()
    {
        if (_session is not { Empty: false } s || s.SavedMeanwhile) return;
        s.SavedMeanwhile = true;
        s.Save();
    }

    /// <summary>The headset's settings from the backup were put back: they are the user's own now, and the game's profile rests.</summary>
    private void ForgetGame()
    {
        if (_session is not { } s) return;
        UseOwnHistory();
        s.Eq = null;
        s.Noise.Clear();
        s.Sidetone.Clear();
        s.Save();
        _session = null;
        _eqPlaying = null;
        _playing = null;
        if (_games.Active != null) _games.Paused = true;
        RestartSaveTimer();
        ShowGame();
    }

    /// <summary>Snapshot of what a teardown restores from an active game session, so async pause can finish cleanup after ShowDisconnected.</summary>
    private sealed record GameRestore(
        GameSession Session,
        GameSession.OwnEq? OwnEq,
        bool ClearNoise,
        bool ClearSidetone,
        GameProfile? Playing,
        bool KeptAfterGame,
        bool ByHand,
        (EqMoment Eq, int Slot)? Hand,
        Func<NovaProDevice, CancellationToken, Task> Send);

    /// <summary>For closing and sleep: what has to be sent to put the user's own settings back, or null.</summary>
    private GameRestore? BackFromGame()
    {
        if (_session is not { } s) return null;
        var eq = s.Live ? s.Eq : null;
        int? noise = CanPutBack(s.Noise) ? s.Noise.Before : null, sidetone = CanPutBack(s.Sidetone) ? s.Sidetone.Before : null;
        if (eq == null && noise == null && sidetone == null) return null;
        if (eq?.Unsaved == true) _saves.Changed(Clock);
        bool curve = s.CurveWritten || _eqDebounce.IsEnabled || _applyingEq;
        var hand = eq != null && s.ByHand ? s.Hand ?? (Moment, SlotNow) : ((EqMoment, int)?)null;
        return new(
            s, eq,
            ClearNoise: s.Noise.ByHand || noise != null,
            ClearSidetone: s.Sidetone.ByHand || sidetone != null,
            _playing, _keptAfterGame, s.ByHand, hand,
            async (d, ct) =>
            {
                if (eq != null && curve) await d.SetCustomEqAsync(eq.Gains, ct);
                if (eq != null && (!curve || eq.Slot != StationProtocol.CustomSlot)) await d.SelectEqPresetAsync(eq.Slot, ct);
                if (noise is int n) await d.SetNoiseModeAsync((NoiseMode)n, ct);
                if (sidetone is int t) await d.SetSidetoneAsync(t, ct);
            });
    }

    // Busy: it is just being sent.
    private bool CanPutBack(GameSession.Held h) => _headsetOn && h is { Before: not null, ByHand: false } && (h.Sent != null || _gameBusy);

    /// <summary>That was sent. A headset that is off gets its settings back when it is on again.</summary>
    private void GameIsBack(GameRestore restore)
    {
        if (_session != restore.Session) return;
        var s = restore.Session;
        if (restore.OwnEq is { } own && s.Eq != null)
        {
            if (!_exiting) OfferMade(restore.Playing, restore.KeptAfterGame, restore.ByHand, restore.Hand);
            if (_exiting) UseOwnHistory(); else ShowOwn(own);
            if (_settings.EqBeforeBlindTest != null) // the comparison began with the game's sound
            {
                _settings.EqBeforeBlindTest = new() { Gains = (double[])own.Gains.Clone(), Slot = own.Slot };
                _settings.Save();
            }
            s.Eq = null;
            s.Hand = null;
            s.CurveWritten = s.ByHand = s.Sending = false;
        }
        if (restore.ClearNoise || s.Noise.ByHand || CanPutBack(s.Noise)) s.Noise.Clear();
        if (restore.ClearSidetone || s.Sidetone.ByHand || CanPutBack(s.Sidetone)) s.Sidetone.Clear();
        s.Save();
        if (s.Empty) _session = null;
        _eqPlaying = null;
        _playing = null;
        ShowGame();
    }

    // ---- Changes by hand: whose are they -----------------------------------------------------------

    private bool HeldByHand => _session is { } s && (s.Noise.ByHand || s.Sidetone.ByHand);

    /// <summary>Make what the headset has now the game's profile.</summary>
    internal void KeepForGame()
    {
        if (_playing is not { } g || _session is not { } s) return;
        EqChangedInGame(); // the last change may still be on its way
        if (s is { Eq: not null, ByHand: true })
        {
            int slot = SlotNow;
            if (slot != StationProtocol.CustomSlot) (g.Preset, g.PresetFile) = (GameSound.StationKey(slot), null);
            else if (_current is { } p && PresetTitle.Text == p.Name) g.Use(p);
            else
            {
                if (SaveForGame(g, (double[])_gains.Clone()) is not { } saved) return;
                ShowMoment(new((double[])_gains.Clone(), saved, saved.Name));
            }
            s.SlotSet = slot;
            s.CurveSet = slot == StationProtocol.CustomSlot ? (double[])_gains.Clone() : null;
            s.ByHand = false;
            _eqPlaying = g.Preset;
        }
        if (s.Noise.ByHand && _hs.Noise is { } noise) { g.Noise = noise; s.Noise.Set = s.Noise.Sent = (int)noise; s.Noise.ByHand = false; }
        if (s.Sidetone.ByHand && _hs.Sidetone is int level) { g.Sidetone = s.Sidetone.Set = s.Sidetone.Sent = level; s.Sidetone.ByHand = false; }
        s.Save();
        GamesChanged(rebuild: true);
    }

    /// <summary>
    /// A curve needs a place to be found again, so it becomes a preset, named after the game. One the user made under that
    /// name is left alone. Null when it couldn't be saved, which is then on the screen.
    /// </summary>
    private EqPreset? SaveForGame(GameProfile g, double[] gains)
    {
        try
        {
            var had = GameSound.Of(g, _presets)?.Preset;
            bool made = had is { Source: PresetSource.Mine, Parametric: null } && (had.Name == g.Name || had.Name.StartsWith(g.Name + " ("));
            var saved = PresetLibrary.SaveMine(made ? had!.Name : PresetLibrary.UniqueMineName(g.Name), gains);
            g.Use(saved);
            ReloadPresets();
            Notices.Remove("keep");
            return saved;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            Notices.Show("keep", NoticeKind.Error, $"Couldn't save the profile for {g.Name}: {e.Message}", ("OK", () => Notices.Remove("keep")));
            return null;
        }
    }

    /// <summary>The user's own sound, or another game's, is about to replace a curve that was made during a game. It exists nowhere else, so offer to keep it.</summary>
    private void OfferMade()
    {
        if (_session is not { Eq: not null, ByHand: true } s) return;
        OfferMade(_playing, _keptAfterGame, true, s.Hand ?? (Moment, SlotNow));
    }

    private void OfferMade(GameProfile? playing, bool keptAfterGame, bool byHand, (EqMoment Eq, int Slot)? hand)
    {
        if (playing is not { } g || keptAfterGame || !byHand || hand is not var (eq, slot)) return;
        if (slot != StationProtocol.CustomSlot || eq.Gains.All(x => x == 0) || (eq.Preset is { } p && eq.Title == p.Name)) return; // easily chosen again
        _settings.MadeInGame = new(g.Path, (double[])eq.Gains.Clone());
        _settings.Save();
        ShowOffer();
    }

    private void ShowOffer()
    {
        Notices.Remove("made");
        if (_exiting || _settings.MadeInGame is not { } made || _settings.Games.FirstOrDefault(x => x.Path == made.Path) is not { } g) return;
        void Answered() { _settings.MadeInGame = null; _settings.Save(); Notices.Remove("made"); }
        Notices.Show("made", NoticeKind.Info, $"The EQ you edited while playing {ShortName(g)} is no longer active. Save it for next time?",
            ($"Keep it for {ShortName(g)}", () =>
            {
                if (SaveForGame(g, made.Gains) == null) return;
                Answered();
                if (_playing == g) _eqPlaying = null; // hear it now
                GamesChanged(rebuild: true);
            }), ("No", Answered));
    }

    /// <summary>What plays now is the user's own from here on.</summary>
    internal void KeepAfterGame()
    {
        if (_session is not { Eq: { } own } s) return;
        s.OwnHistory?.Before(OwnMoment(own));
        own.Slot = SlotNow;
        own.Gains = (double[])_gains.Clone();
        own.Preset = _current?.Key;
        own.Title = PresetTitle.Text;
        own.Unsaved = true;
        s.Save();
        if (_current is { } p)
        {
            _settings.LastPreset = p.Name;
            _settings.LastPresetKey = p.Key;
            _settings.Save();
        }
        _keptAfterGame = true;
        ShowGame();
    }

    // ---- Saying so ---------------------------------------------------------------------------------

    /// <summary>On the Games page, or above the others.</summary>
    private void ShowGame()
    {
        if (_exiting) return;
        bool here = TabGames.IsChecked == true;
        PageGames.ShowPlaying(_games.Playing);
        ShowTrayText();
        RefreshFlyout();
        var (bar, other) = here ? (PageGames.Now, Notices) : (Notices, PageGames.Now);
        other.Remove("game");
        if (_shownModel is { } model)
        {
            if (here) bar.Show("game", NoticeKind.Info, $"Game profiles write to the headset, and BaseDeck only reads the {model.Name} for now. You can add games here, but they won't switch automatically yet.");
            else bar.Remove("game");
            return;
        }
        // The game is over or paused, but its sound is still there.
        if (_games.Playing == null && _session?.Eq != null && _gameFailures > 0 && !_gameBusy && _dev != null)
        {
            bar.Show("game", NoticeKind.Warning, "Couldn't restore your normal sound settings yet. BaseDeck will keep retrying.", ("Try now", StartSync));
            return;
        }
        if (_games.Active is not { } g) { bar.Remove("game"); return; }

        string name = ShortName(g);
        var sound = GameSound.Of(g, _presets);
        void Say(NoticeKind kind, string text, params (string, Action)[] buttons) => bar.Show("game", kind, text, buttons);
        (string, Action) pause = ("Pause", () => PauseGame(true)), keep = ($"Keep this for {name}", KeepForGame);

        if (_dev == null || !_hs.Station) { if (here) Say(NoticeKind.Info, $"{name} is running. Its profile will apply as soon as the base station connects."); else bar.Remove("game"); }
        else if (_dev.ReadOnlyReason != null) { if (here) Say(NoticeKind.Warning, $"{name} is running, but BaseDeck can't change anything on this base station."); else bar.Remove("game"); }
        else if (_games.Paused) Say(NoticeKind.Info, $"The profile for {name} is paused until the game closes.", ("Resume", () => PauseGame(false)));
        else if (_session is { Eq: not null, ByHand: true } && !_keptAfterGame)
            Say(NoticeKind.Info, $"You changed the sound while playing {name}. Your changes stay active until the game closes, then your normal sound will be restored.", keep, ("Keep it after the game too", KeepAfterGame));
        else if (_session is { Eq: not null, ByHand: true })
            Say(NoticeKind.Info, $"You changed the sound while playing {name}. It will stay active after the game closes too.", keep);
        else if (HeldByHand) Say(NoticeKind.Info, $"You changed the {(_session!.Noise.ByHand ? _session.Sidetone.ByHand ? "noise control and sidetone" : "noise control" : "sidetone")} while playing {name}. Your change stays active.", keep);
        else if (g.Preset != null && sound == null)
            Say(NoticeKind.Warning, $"The preset for {name} is missing, so the EQ wasn't changed.", here ? pause : ("Choose another", () => ShowPage(TabGames)));
        else if (sound != null && _eqPlaying == null && !_gameBusy)
        {
            if (SoundKnown || _gameFailures > 0) Say(NoticeKind.Warning, $"Couldn't apply the profile for {name}.", ("Try again", StartSync));
            else Say(NoticeKind.Info, $"{name} is running. Its EQ waits until the headset turns on so BaseDeck can read and later restore your normal EQ.");
        }
        else if (Describe(g, sound) is { Length: > 0 } what) Say(NoticeKind.Info, $"Active profile for {name}: {what}. Your normal sound returns when the game closes.", pause);
        else if (here) Say(NoticeKind.Info, $"{name} is running, but its profile has no changes configured yet. Pick settings for it below.");
        else bar.Remove("game");
    }

    private string Describe(GameProfile g, GameSound? sound)
    {
        var parts = new List<string>();
        if (sound is { } s) parts.Add(_session?.ByHand == true ? "your own changes" : s.Name);
        if (g.Noise is { } n) parts.Add(n switch { NoiseMode.Anc => "noise canceling", NoiseMode.Transparency => "transparency", _ => "noise control off" });
        if (g.Sidetone is int t) parts.Add("sidetone " + GamesPage.SidetoneNames[t].ToLowerInvariant());
        if (parts.Count > 0 && !_headsetOn && (g.Noise != null || g.Sidetone != null)) parts[^1] += " (once the headset is on)";
        return string.Join(", ", parts);
    }

    // ---- The list ----------------------------------------------------------------------------------

    private void PresetsForGames()
    {
        if (_programs == null) return; // the page isn't up yet
        if (GameSound.FollowRenames(_settings.Games, _presets)) _settings.Save();
        PageGames.ShowGames(_settings.Games, _presets);
        EqChangedInGame(); // what was changed by hand may just have been saved as the game's preset
        if (GameHasEq && _playing is { Preset: not null } g && GameSound.Of(g, _presets) == null) StartSync(); // it was deleted just now
        else ShowGame();
    }

    private void GamesChanged(bool rebuild)
    {
        _settings.Save();
        if (rebuild) PageGames.ShowGames(_settings.Games, _presets);
        WatchGames();
        StartSync();
        UpdateExitButton();
    }

    private async Task PickGameAsync()
    {
        if (_programs is not { } programs || _picking) return; // clicked twice
        _picking = true;
        object oldLabel = PageGames.PickBtn.Content;
        PageGames.PickBtn.IsEnabled = false;
        PageGames.PickBtn.Content = "Looking…";
        try
        {
            var open = programs.WithWindows();
            var items = await Task.Run(() => open.Select(p => new GamePicker.Item(p, GameName.OfFile(p.Path!, p.Title), programs.Icon(p.Path!))).ToList());
            if (_exiting) return;
            var ask = new GamePicker(items) { Owner = this };
            if (ask.ShowDialog() == true && ask.Chosen is { } c) AddGame(c.Program.Path!, c.Name, c.Program.Package);
        }
        finally
        {
            _picking = false;
            PageGames.PickBtn.Content = oldLabel;
            PageGames.PickBtn.IsEnabled = true;
        }
    }

    private void BrowseGame()
    {
        var ask = new Microsoft.Win32.OpenFileDialog { Title = "Choose game executable or shortcut", Filter = "Programs and shortcuts|*.exe;*.lnk;*.url", CheckFileExists = true, DereferenceLinks = false };
        if (ask.ShowDialog(this) != true) return;
        if (ask.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) AddGame(ask.FileName, GameName.OfFile(ask.FileName), GameMatch.FamilyOf(ask.FileName));
        else if (GameShortcut.Follow(ask.FileName, GameShortcut.SteamFolder()) is { } found) AddGame(found.Path, found.Name ?? GameName.OfFile(found.Path), GameMatch.FamilyOf(found.Path));
        else Notices.Show("games", NoticeKind.Warning, "That shortcut doesn't point to a program BaseDeck recognizes. Start the game and click \"Add the game I'm playing\" instead.", ("OK", () => Notices.Remove("games")));
    }

    internal GameProfile AddGame(string path, string name, string? package = null)
    {
        Notices.Remove("games");
        var g = _settings.Games.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
            || (package != null && x.Package == package && x.Exe.Equals(System.IO.Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)));
        if (g != null) Notices.Show("games", NoticeKind.Info, $"{g.Name} is already in the list.", ("OK", () => Notices.Remove("games")));
        else
        {
            g = new GameProfile { Name = name, Path = path, Package = package };
            if (!GameHasEq && _current is { } p && PresetTitle.Text == p.Name) g.Use(p); // what is on now is the likeliest wish
            _settings.Games.Add(g);
            GamesChanged(rebuild: true);
        }
        PageGames.Focus(g);
        return g;
    }

    internal void RemoveGame(GameProfile g)
    {
        int at = _settings.Games.IndexOf(g);
        if (at < 0) return;
        bool focused = PageGames.IsKeyboardFocusWithin;
        _settings.Games.RemoveAt(at);
        GamesChanged(rebuild: true);
        Notices.Show("games", NoticeKind.Info, $"Removed {g.Name} from the list.", ("OK", () => Notices.Remove("games")), ("Undo", () =>
        {
            Notices.Remove("games");
            _settings.Games.Insert(Math.Min(at, _settings.Games.Count), g);
            GamesChanged(rebuild: true);
            PageGames.Focus(g);
        }));
        // The keyboard goes on where it was: at the game that took this one's place.
        if (!focused) return;
        if (_settings.Games.Count > 0) PageGames.Focus(_settings.Games[Math.Min(at, _settings.Games.Count - 1)]);
        else PageGames.PickBtn.Focus();
    }
}

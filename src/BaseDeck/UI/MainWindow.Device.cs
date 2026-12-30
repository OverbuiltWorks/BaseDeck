using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Eq;
using BaseDeck.Games;
using BaseDeck.Presets;

namespace BaseDeck.UI;

// The base station: connecting, following its state, writing, saving, and everything that can interrupt that.
public partial class MainWindow
{
    /// <summary>Total shared budget across mix-dial restore, EQ/game flush, and screen care during sleep/shutdown (well under Windows' 2 s limit).</summary>
    internal const int SleepTeardownBudgetMs = 1200;

    [Flags] internal enum PauseReason { None = 0, Sleep = 1, OtherUser = 2 }
    private bool _paused;          // has let go of everything, for one of these reasons
    private PauseReason _pausedFor;
    private Task _pauseTask = Task.CompletedTask;
    private int _resumeSeq;
    private DateTime _wakingUntil;
    private IntPtr _suspendNotifyHandle;
    private IntPtr _deviceNotifyHandle;
    private HwndSource? _hwndSource;
    private readonly DispatcherTimer _usbChangeDebounce = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private bool _restoring;
    private bool _headsetOn;
    private bool? _ggRunning;
    private bool _ggNoticeDismissed;
    private HeadsetBackup? _backup;
    private readonly SaveSchedule _saves = new();
    private long _lastVolumeActivity;
    private bool _wasAbsent;       // no base station the last time we looked
    private DateTime? _absentSince;
    private int _unanswered;       // connections in a row that got no answer
    private bool _unsavedWhenGone; // when the connection broke off; the base station may have kept its power
    private bool _heardWhileConnecting;
    private bool _settingsPending; // the headset has linked but not told its settings yet
    private int _writeSeq;         // counts writes, so a reading from before one isn't shown after it
    private DateTime _lastWrite;   // of any setting, by Clock
    private object? _refreshPlanned;

    /// <summary>Only for measuring gaps: goes on evenly when someone sets the PC's clock.
    /// It doesn't start at zero, so that also just after the PC has started an hour can be taken off.</summary>
    private static DateTime Clock => DateTime.UnixEpoch.AddMilliseconds(Environment.TickCount64);

    private async Task ConnectAsync()
    {
        if (_exiting || _paused || _dev != null || _connecting) return;
        _connecting = true;
        NovaProDevice? dev = null;
        try
        {
            dev = await Task.Run(_services.OpenStation);
            if (_exiting || _paused) { dev?.Dispose(); return; }
            if (dev == null)
            {
                if (await ConnectModelAsync()) return;
                if (_exiting || _paused) return;
                _wasAbsent = true;
                // Right after wake, give USB enumeration a short grace window so ConnDot doesn't flash Amber -> Red -> Green.
                if (Clock < _wakingUntil) { ShowConnection("Warn", "Reconnecting…"); return; }
                // A cable that was pulled out for a moment needs no advice; one that isn't there at the start does.
                _absentSince ??= _everConnected ? Clock : DateTime.MinValue;
                if (!_exiting && !_paused) ShowDisconnected(notice: Clock - _absentSince > TimeSpan.FromSeconds(10) ? HowToConnect : null, kind: NoticeKind.Info);
                return;
            }
            if (_exiting || _paused) { dev.Dispose(); return; }
            _dev = dev;
            ShowModelPage(null);
            dev.EventReceived += r => Dispatcher.BeginInvoke(() => OnDeviceEvent(dev, r));
            dev.Disconnected += () => Dispatcher.BeginInvoke(() => OnDisconnected(dev));
            if (_wasAbsent)
            {
                _wasAbsent = false;
                ShowConnection("Warn", "Base station is starting…");
                await Task.Delay(_services.StartTime);
                if (_exiting || _paused || _dev != dev) return;
            }

            // Only listen until the replies have proved to be what this app expects.
            var state = await dev.ReadStateAsync();
            if (_exiting || _paused || _dev != dev) return;
            if (dev.ReadOnlyReason != null && (++_unanswered < 3 || !state.Responding))
            {
                // No answer, or half of one: normal for a few seconds after it gets power.
                LetGo(dev);
                if (_unanswered < 3) ShowDisconnected("Base station is starting…", dot: "Warn");
                else ShowDisconnected("Base station isn't responding", "The base station is plugged in, but it isn't responding. Unplug its USB cable, wait a few seconds, and plug it back in.");
                return;
            }
            _unanswered = 0;
            _absentSince = null;
            _wakingUntil = DateTime.MinValue;
            _everConnected = true;
            Notices.Remove("connection");
            if (dev.ReadOnlyReason == null && (_backup = HeadsetBackup.Keep(dev.ProductId, state, _backup)) == null) RefreshSoon(2000);
            ShowBackup();
            if (dev.ReadOnlyReason == null) // before a game or the page takes "no EQ" for what the user has chosen
            {
                if (_settings.ComparingWithoutEq && state.EqPreset == 0 && await RunDevice(d => d.SelectEqPresetAsync(StationProtocol.CustomSlot), save: false)) state.EqPreset = StationProtocol.CustomSlot;
                if (_exiting || _paused || _dev != dev) return;
            }
            ShowState(state);
            if (state.SettingsPending) RefreshWhenLinked();
            if (_unsavedWhenGone && dev.ReadOnlyReason == null) { _unsavedWhenGone = false; ScheduleSave(); }
            ShowModelNotice(dev, state);
            _ = NoteOtherHeadsetsAsync(dev);
            if (state.StationVolume is int v) _bridge?.OnHardwareVolume(v);
            _bridge?.Refresh();
            _blindTries = 0;
            await EndBlindTestAsync();
            await CheckGgAsync();
            if (_exiting || _paused || _dev != dev) return;
            ScreenConnected();
            await SettleDialAsync(state.SonarModeOn);
        }
        catch (StationUnavailableException ex)
        {
            if (dev != null && _dev == dev) LetGo(dev);
            if (!_exiting && !_paused) ShowDisconnected("Base station is in use", ex.Message + " Close SteelSeries GG or other headset apps; BaseDeck will keep retrying.");
        }
        catch (Exception ex)
        {
            // Pulled out halfway through is normal; the reconnect timer tries again.
            if (ex is not (OperationCanceledException or ObjectDisposedException or System.IO.IOException)) App.Log(ex);
            if (dev != null && _dev == dev) LetGo(dev);
            if (!_exiting && !_paused) ShowDisconnected();
        }
        finally { _connecting = false; }
        if (_heardWhileConnecting) RefreshSoon(); // it may have been after the reading
        _heardWhileConnecting = false;
    }

    private void LetGo(NovaProDevice dev)
    {
        if (_dev == dev) _dev = null;
        dev.Dispose();
    }

    private void OnDisconnected(NovaProDevice dev)
    {
        if (_exiting || _paused || _dev != dev) return;
        LetGo(dev);
        _wasAbsent = true; // if it comes back, it has just started
        ShowDisconnected();
    }

    private bool _everConnected;
    private const string HowToConnect = "Connect the Arctis Nova Pro Wireless base station to this PC with its USB cable and BaseDeck will connect automatically. " +
        "Bluetooth or the headset's charging cable alone won't work. Other Arctis Nova headsets are read-only unless you turn on experimental writes for them.";


    private void ShowDisconnected(string status = "Base station not found", string? notice = null, NoticeKind kind = NoticeKind.Warning, string dot = "Bad")
    {
        GameUnplugged();
        _headsetOn = false;
        _settingsPending = false;
        _comparing = false;
        _eqShown = false;
        _unsavedWhenGone |= _saves.Pending; // this runs again with every try to connect
        _saves.Forget(); // unsaved changes may have gone with the power; if not, they are saved after connecting
        _saveTimer.Stop();
        ShowConnection(dot, status);
        if (notice != null) Notices.Show("connection", kind, notice); else Notices.Remove("connection");
        _connectionAdvice = notice;
        AskDial(false);
        Notices.Remove("model");
        Notices.Remove("write");
        Notices.Remove("others");
        Notices.Remove("screen");
        ForgetStation();
        _hs = new HeadsetStatus();
        _refreshPlanned = null;
        UpdateBattery(null, null, false, false);
        SetDeviceControlsEnabled();
        _bridge?.OnHardwareGone();
        PublishHeadset();
        ShowBridgeStatus();
        ShowModel();
    }

    private string _connDot = "Bad";
    private void ShowConnection(string brush, string text)
    {
        _connDot = brush;
        ConnDot.Use(System.Windows.Shapes.Shape.FillProperty, brush);
        ConnText.Say(text);
    }

    private void ShowModelNotice(NovaProDevice dev, DeviceState s)
    {
        ConnText.ToolTip = $"Model {dev.ProductId:X4}, firmware {s.Firmware ?? "unknown"}";
        if (dev.ReadOnlyReason is string why)
            Notices.Show("model", NoticeKind.Warning, $"BaseDeck is in read-only mode and won't change settings because {why} " +
                $"Please report this with your model ({dev.ProductId:X4}) and firmware ({s.Firmware ?? "unknown"}).");
        else if (dev.ProductId != NovaProDevice.TestedProductId && !_settings.ModelNoticeSeen.Contains($"{dev.ProductId:X4}"))
            Notices.Show("model", NoticeKind.Info, $"BaseDeck hasn't been tested on this base station model ({dev.ProductId:X4}). It's responding normally, " +
                "and your settings were backed up before any changes.", ("Got it", () =>
                {
                    _settings.ModelNoticeSeen.Add($"{dev.ProductId:X4}");
                    _settings.Save();
                    Notices.Remove("model");
                }));
        else Notices.Remove("model");
    }

    // ---- SteelSeries GG -----------------------------------------------------------------------

    /// <summary>
    /// GG, while Sonar runs, makes the dial mix game and chat instead of changing the volume, and leaves it so when it
    /// doesn't shut down cleanly. Undo that only when the user has said so, and never fight a running GG over it.
    /// </summary>
    private async Task SettleDialAsync(bool? chatMix)
    {
        _ggLeft = false;
        if (WantsMixDial) { AskDial(false); await ApplyMixDialAsync(); return; }
        EndDialMix(); // GG may have started while the PC slept
        ShowDial(chatMix);
        // Whoever has chosen BaseDeck's own mix for the dial gets it back when GG has quit: there is nothing to ask.
        if (chatMix != true || _settings.Dial == "chatmix" || _settings.MixDial || _dev?.ReadOnlyReason != null) { AskDial(false); return; }
        if (_settings.Dial == "volume" && _ggRunning != true) { AskDial(false); await SetDialAsync(false); return; }
        AskDial(true);
    }

    private bool _ggLeft;  // GG has quit, and what it did with the dial is still to be read
    private bool _askDial; // GG has set the dial to mix game and chat, and the user is asked whether that should stay

    private void AskDial(bool ask)
    {
        _askDial = ask;
        ShowGgNotice();
    }

    private const string SonarMicrophone = "If Discord is set to Sonar's microphone, switch it to the headset mic instead; Sonar devices go silent without GG.";

    /// <summary>One message about GG at a time: while it runs, the question about the dial is part of the warning.</summary>
    private void ShowGgNotice()
    {
        bool runs = _ggRunning == true && _dev != null;
        void Answered(Action action) { _ggNoticeDismissed = runs; action(); }
        (string, Action)[] answers =
        [
            ("Make it a volume dial", () => Answered(() => _ = ChooseDialAsync(false))),
            ("Leave it", () => Answered(() =>
            {
                _settings.Dial = "chatmix"; // only remembered: nothing is sent
                _settings.Save();
                AskDial(false);
            })),
        ];
        if (_askDial && !runs && !_ggLeft)
            Notices.Show("dial", NoticeKind.Info, "SteelSeries GG left the headset dial in ChatMix mode, which does nothing while GG isn't running. " +
                "BaseDeck can switch it back to volume or use it for BaseDeck's mix. You can change this anytime under Dial.",
                answers[0], ("Use it for BaseDeck's mix", () => _ = ChooseMixDialAsync(true)), answers[1]);
        else Notices.Remove("dial");

        if (runs && _askDial)
            Notices.Show("gg", NoticeKind.Warning, "SteelSeries GG is running and has the headset dial set to ChatMix. Both apps control the same headset, " +
                "so GG may overwrite changes made here, including the dial. To use BaseDeck alone, right-click GG's tray icon and choose Quit. " + SonarMicrophone, answers);
        else if (runs && !_ggNoticeDismissed)
            Notices.Show("gg", NoticeKind.Warning, "SteelSeries GG is running. Both apps control the same headset, so GG may overwrite changes made here. " +
                "To use BaseDeck alone, right-click GG's tray icon and choose Quit. " + SonarMicrophone, ("OK", () => Answered(ShowGgNotice)));
        else Notices.Remove("gg");
    }

    private void ShowDial(bool? chatMix)
    {
        bool was = _loading;
        _loading = true;
        DialVolume.IsChecked = chatMix == false;
        DialMix.IsChecked = chatMix == true;
        ShowMixDial();
        _loading = was;
    }

    private async void OnDial(object sender, RoutedEventArgs e)
    {
        if (!_loading) await ChooseDialAsync(sender == DialMix);
    }

    private async Task ChooseDialAsync(bool chatMix)
    {
        _settings.Dial = chatMix ? "chatmix" : "volume";
        ForgetMixDial();
        _settings.Save();
        AskDial(false);
        await SetDialAsync(chatMix);
    }

    private async Task SetDialAsync(bool chatMix)
    {
        if (await RunDevice(d => d.SetDialAsync(chatMix), save: false)) ShowDial(chatMix);
        else if (_dev != null) ShowDial(!chatMix); // the button that was clicked is already checked
    }

    private async Task CheckGgAsync()
    {
        bool ran = _ggRunning == true;
        try { _ggRunning = await Task.Run(_services.GgRunning); }
        catch (Exception e) { App.Log(e); return; }
        _ggLeft |= ran && _ggRunning == false;
        if (_exiting) return;
        ShowModel();
        if (_mixDialSent != null && !WantsMixDial) _ = ApplyMixDialAsync(); // the dial is GG's now, or giving it back failed
        ShowMixDial();
        if (_ggRunning != true) _ggNoticeDismissed = false;
        ShowGgNotice();
    }

    // ---- Backup -------------------------------------------------------------------------------

    private void ShowBackup()
    {
        // Half of them live in the headset and would be lost on one that is off.
        RestoreBtn.IsEnabled = CanRestore && !_restoring;
        BackupText.Text = _backup == null
            ? "Your headset's settings are backed up automatically the first time it connects, before BaseDeck changes anything."
            : _backup.Unwritten is { } why ? $"The headset's settings couldn't be backed up yet: {why}"
            : $"BaseDeck backed up your headset settings on {_backup.Taken:MMMM d, yyyy}." + (_headsetOn ? "" : " Turn the headset on to restore them.");
    }

    private bool CanRestore => _backup != null && _dev is { ReadOnlyReason: null } && _hs.Station && _headsetOn;

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (_backup is not { } b || _restoring) return;
        if (!Prompt.Confirm(this, "Restore original settings", $"Restore the EQ, output gain, noise control, mic, mute light, power, dial, and base station settings backed up on {b.Taken:MMMM d, yyyy}?\n\n" +
                "Your current volume and saved presets won't be changed." +
                (b.Changes(StationSetting.WirelessMode, _station) ? "\n\nThis also changes wireless mode, so audio may cut out briefly." : ""),
                "Restore")) return;
        await RestoreBackupAsync();
    }

    internal async Task RestoreBackupAsync()
    {
        if (_backup is not { } b || !CanRestore || _restoring) return;
        _restoring = true;
        object oldLabel = RestoreBtn.Content;
        RestoreBtn.IsEnabled = false;
        RestoreBtn.Content = "Restoring…";
        try
        {
            var before = _settings.EqBeforeBlindTest;
            _settings.EqBeforeBlindTest = null; // putting that back meanwhile would undo some of this
            if (!await RunDevice(d => b.RestoreAsync(d))) { _settings.EqBeforeBlindTest ??= before; return; }
            if (before != null) _settings.Save();
            ForgetGame();
            _comparing = false; // what was restored is what stays
            if (b.WindowsMicLevel is float level) _micLevel.SetScalar(level);
            if (b.ChatMix is bool mix)
            {
                // Without the mix: back to not having been asked, rather than to undoing GG's setting unasked.
                _settings.Dial = mix ? "chatmix" : _settings.Dial == "chatmix" ? null : _settings.Dial;
                ForgetMixDial();
                _settings.Save();
                ShowDial(mix);
                AskDial(false);
            }
            await RefreshStateAsync();
            Notices.Show("backup", NoticeKind.Info, "Original headset settings restored.", ("OK", () => Notices.Remove("backup")));
        }
        finally
        {
            _restoring = false;
            RestoreBtn.Content = oldLabel;
            ShowBackup();
        }
    }

    // ---- Following the hardware ----------------------------------------------------------------

    /// <summary>The headset dial and base-station knob change the volume on the hardware: follow them.</summary>
    internal async Task PollVolumeAsync(bool now = true)
    {
        var dev = _dev;
        if (_exiting || dev == null || _pollingVolume || _connecting) return;
        // Ask often while something is happening or shown, and half as often otherwise. Knob events ask at once.
        if (!now && !IsVisible && _flyout?.IsVisible != true && Environment.TickCount64 - _lastVolumeActivity > 10_000 && (_volumePollTick++ & 1) != 0) return;
        _pollingVolume = true;
        int turns = _knobTurns;
        try
        {
            if (await dev.ReadStationAsync() is not { } a || _exiting || _dev != dev) return;
            if (turns != _knobTurns) return; // turned meanwhile: this is from before, so read again
            if (a.Volume == _knobSaid) _knobKnown = true;
            if (_bridge != null && NovaProDevice.VolumeSteps >= a.Volume && VolumeBridge.RawToPercent(a.Volume) != _bridge.Percent) _lastVolumeActivity = Environment.TickCount64;
            if (dev.ReadOnlyReason != null) { _bridge?.OnHardwareGone(); return; } // or the volume keys would be taken without doing anything
            _bridge?.OnHardwareVolume(a.Volume);
            // The same reply holds other settings: catch changes made elsewhere (skip right after our own writes).
            if (_micWriter?.Busy != true && !WroteRecently)
            {
                bool was = _loading;
                _loading = true;
                try
                {
                    int st = a.Sidetone;
                    if (st != _hs.Sidetone) { SidetoneButtons[st].IsChecked = true; _hs.Sidetone = st; if (_headsetSettled) SetByHandInGame(_session?.Sidetone, st); }
                    if (a.Gain is 1 or 2) (a.Gain == 2 ? GainHigh : GainLow).IsChecked = true;
                    if (a.EqSlot != _soundSlot) RefreshSoon();
                    if (a.MicVolume is int mv and >= 1 and <= 10)
                    {
                        _hs.MicVolume = mv;
                        int combined = MicLevel.Combine(mv, _micLevel.GetScalar() ?? 1f);
                        // Windows rounds its level to whole dB: ignore ±1 % read-back noise.
                        if (_micPercent is not int cur || Math.Abs(cur - combined) > 1)
                        { _micPercent = combined; MicSlider.Value = combined; UpdateSliderLabels(); }
                    }
                }
                finally { _loading = was; }
                PublishHeadset();
            }
        }
        catch (Exception e) { LogUnlessGone(e); }
        finally { _pollingVolume = false; }
        if (turns != _knobTurns) _ = PollVolumeAsync();
    }
    private int _volumePollTick, _knobTurns, _knobSaid = -1;
    private bool _knobKnown;

    /// <summary>A reading, or the base station's own echo, may still be from before our last write.</summary>
    private bool WroteRecently => Clock - _lastWrite < TimeSpan.FromMilliseconds(1000);

    /// <summary>Talking to a base station that was just unplugged fails in these ways; the reconnect timer deals with it.</summary>
    private static void LogUnlessGone(Exception e)
    {
        if (e is not (OperationCanceledException or ObjectDisposedException or System.IO.IOException)) App.Log(e);
    }

    /// <summary>Some settings live in the headset and can't be read or changed while it is off.</summary>
    private void SetDeviceControlsEnabled()
    {
        bool station = _dev is { ReadOnlyReason: null } && _hs.Station;
        bool headset = station && _headsetOn;
        VolSlider.IsEnabled = MuteBtn.IsEnabled = station && _bridge != null;
        foreach (var c in new UIElement[] { SmCustom, SmFlat, SmBass, SmFocus, SmSmiley, GainLow, GainHigh, DialVolume, DialMix }) c.IsEnabled = station;
        foreach (var c in new UIElement[] { NcOff, NcTr, NcAnc, MicSlider, St0, St1, St2, St3, LedSlider, AutoOffSlider }) c.IsEnabled = headset;
        ShowMicMuted();
        ApplyStatus.Text = BaseApplyStatus;
        _transientStatus = null;
        _statusRevert.Stop();
        DeviceDisabledNote.Text = _dev == null || !_hs.Station
            ? "Connect your base station via USB to change device settings."
            : _dev.ReadOnlyReason != null ? "Connected in read-only mode. Device settings cannot be changed."
            : !_headsetOn ? "Turn the headset on to change noise control, microphone, and power settings."
            : "";
        DeviceDisabledNote.Visibility = DeviceDisabledNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowBackup();
        if (!station) _comparing = false;
        ShowStation();
        ShowHistory();
        UpdateTransparencyEnabled();
        ShowWelcomeState();
        ShowOutput();
        ShowMixDial();
    }

    private void ShowState(DeviceState s)
    {
        _loading = true;
        try
        {
            _hs.Station = true;
            _settingsPending = s.SettingsPending;
            _hs.Apply(s);
            if (s.HeadsetBattery != null) ShowPower(s.HeadsetBattery.Value, s.SpareBattery, s.HeadsetOnline, s.HeadsetCharging);
            else ShowConnection("Warn", "Base station connected");
            if (s.Noise is NoiseMode nm) NoiseButton(nm).IsChecked = true;
            if (s.TransparencyLevel is int tl and >= 1 and <= 10) TrSlider.Value = tl;
            if (s.Gain is int g and (1 or 2)) (g == 2 ? GainHigh : GainLow).IsChecked = true;
            if (s.MicVolume is int mv and >= 1 and <= 10)
            {
                _micPercent = MicLevel.Combine(mv, _micLevel.GetScalar() ?? 1f);
                MicSlider.Value = _micPercent.Value;
            }
            if (s.Sidetone is int st and >= 0 and <= 3) SidetoneButtons[st].IsChecked = true;
            if (s.MicLed is int ml and >= 1 and <= 10) LedSlider.Value = ml;
            if (s.AutoOff is int ao and >= 0 and <= 6) AutoOffSlider.Value = ao;
            UpdateSliderLabels();

            // Show what the base station is actually playing.
            if (s.EqPreset != null) ShowSoundMode(s.EqPreset);
            if (s.CustomEq != null && !EditingEq) ShowStationEq(BeforeBlindTest?.Gains ?? s.CustomEq); // what was only compared isn't the user's
        }
        finally { _loading = false; }
        ShowStation(s);
        SetDeviceControlsEnabled();
        PublishHeadset();
        ShowBridgeStatus();
        _ = SyncGameAsync();
    }

    private const string EqOnStation = "Custom EQ (on base station)";
    private bool _eqShown;
    private bool EditingEq => _blindTest || _eqDebounce.IsEnabled || _applyingEq || _eqSliders.Any(s => s.IsMouseCaptureWithin);

    /// <summary>
    /// The middle panel always shows the curve in the Custom slot, whichever sound mode is playing. Another program,
    /// another PC or an unsaved change lost to a power cut can make it differ from what was on screen.
    /// </summary>
    private void ShowStationEq(double[] gains)
    {
        bool same = gains.SequenceEqual(_gains);
        if (_eqShown && same) return;
        // Made while the base station was away, or lost with its power: Undo brings it back.
        if (!_eqShown && !same && !GameHasEq && _history.CanUndo) BeforeEqChange();
        _eqShown = true;
        var match = GameHasEq && GameSound.Of(_playing, _presets)?.Preset is { } game && game.HardwareGains.SequenceEqual(gains) ? game
            : _presets.FirstOrDefault(p => p.Key == _settings.LastPresetKey) ?? _presets.FirstOrDefault(p => p.Name == _settings.LastPreset);
        if (match != null && !match.HardwareGains.SequenceEqual(gains)) match = null;
        _current = match;
        _presetSelectionSeq++;
        SetGains(gains, match?.Parametric);
        ShowPresetHeader(match, match?.Name ?? (gains.All(g => g == 0) ? "Flat" : EqOnStation));
        bool was = _loading;
        _loading = true;
        PresetList.SelectedItem = match;
        _loading = was;
    }

    /// <summary>Send the headset status to pipe clients if it changed.</summary>
    private void PublishHeadset()
    {
        ShowMicMuted();
        var json = _hs.ToJson();
        if (json == _lastHeadsetJson) return;
        _lastHeadsetJson = json;
        PageMic.ShowHeadset(WhyVoiceSilent);
        _bridge?.PublishHeadset(json);
    }

    private void ShowPower(int battery, int? spare, bool online, bool charging)
    {
        bool changed = online != _headsetOn;
        _headsetOn = online;
        _hs.SetPower(battery, spare, online, charging);
        UpdateBattery(battery, spare, online, charging);
        CheckLowBattery(battery, spare, online, charging);
        ScreenPower(battery, spare, online, charging);
        ShowConnection(online ? "Good" : "Warn", online ? "Connected" : "Headset is off");
        if (changed) { SetDeviceControlsEnabled(); HeadsetOnInGame(online); }
    }

    private void UpdateBattery(int? headset, int? spare, bool online, bool charging)
    {
        BatteryPanel.Children.Clear();
        BatteryPanel.Children.Add(BatteryBadge.Create("Headset", online ? headset : null, charging, online ? null : (_dev == null ? "—" : "off")));
        // A spare battery reports a level only while it sits in the base station's charging slot.
        if (spare is int sp)
        {
            BatteryPanel.Children.Add(new FrameworkElement { Width = 14 });
            BatteryPanel.Children.Add(BatteryBadge.Create("Base station", sp, true, null)); // the slot charges it
        }
    }

    internal async Task PollBatteryAsync()
    {
        bool ggRan = _ggRunning == true;
        await CheckGgAsync();
        var dev = _dev;
        if (_exiting || dev == null || _connecting) return;
        if (ggRan != (_ggRunning == true)) { ShowScreenCare(); _ = LookAtScreenAsync(); }
        try
        {
            if (_ggLeft)
            {
                // It may have given the dial back, or left it.
                var s = await dev.ReadStateAsync();
                if (_exiting || _dev != dev) return;
                if (s.Responding && s.SonarModeOn is bool mix) await SettleDialAsync(mix);
            }
            if (await dev.ReadBatteryAsync() is not { } b || _exiting || _dev != dev) return;
            bool cameOn = b.Online && !_headsetOn;
            ShowPower(b.Headset, b.Spare, b.Online, b.Charging);
            _hs.MicMuted = b.MicMuted;
            PublishHeadset();
            // Or the last reading failed, or the noise button was pressed while nobody listened yet.
            if (cameOn || dev.Unread || _settingsPending || !_eqShown || b.Noise is { } noise && noise != _hs.Noise && !WroteRecently) RefreshSoon();
            if (_gameFailures > 0) { _gameFailures = 0; RefreshSoon(); } // it answers again: finish what a game began
            _blindTries = 0;
            await EndBlindTestAsync();
        }
        catch (Exception e) { LogUnlessGone(e); }
    }

    private void OnDeviceEvent(NovaProDevice dev, byte[] r)
    {
        if (_exiting || _dev != dev || r.Length < 3 || r[0] != StationProtocol.EventReport) return;
        if (_connecting) { _heardWhileConnecting = true; return; }
        bool mixDial = r[1] == StationProtocol.ChatMixMoved && (_mixDialOn == dev || _mixDialBusy);
        if (!mixDial) ScreenSaw(r[1]); // our dial can waver by itself: only a turn counts
        switch (r[1])
        {
            case StationProtocol.Volume: // the dial or the knob was turned
                _knobTurns++;
                _knobSaid = r[2];
                // Once a reading has shown that the event names the new volume, there is no need to wait for one.
                if (_knobKnown && dev.ReadOnlyReason == null) _bridge?.OnHardwareVolume(_knobSaid);
                _ = PollVolumeAsync();
                break;
            case 0xB7: // battery / power
                if (r.Length > 4 && r[2] <= 8 && r[3] <= 8)
                {
                    bool on = r[4] is 0x02 or 0x04 or 0x08;
                    // The event doesn't say whether the headset is linked: when it seems to have come on, ask.
                    if (on == _headsetOn || !on) ShowPower(NovaProDevice.BatteryPercent(r[2]), r[3] == 0 ? null : NovaProDevice.BatteryPercent(r[3]), on, r[4] == 0x02);
                    PublishHeadset();
                    if (on != _headsetOn) RefreshWhenLinked();
                }
                break;
            case 0xB5: // radio link changed
                RefreshWhenLinked();
                break;
            case StationProtocol.ChatMixMoved when mixDial:
                OnMixDial(r);
                break;
            case StationProtocol.ChatMixMoved: // the dial moved the game/chat mix, so GG's mode is on whatever the flag says
                if (DialMix.IsChecked != true && !WroteRecently) _ = SettleDialAsync(true);
                break;
            // Changed on the headset or the base station, or the echo of our own write: read what it is now.
            case StationProtocol.EqSlot or 0x31 or StationProtocol.Gain or StationProtocol.Sidetone or StationProtocol.MicVolume
                or StationProtocol.MicLed or StationProtocol.AutoOff:
                RefreshSoon();
                break;
            case StationProtocol.Mix:
            case var op when Enum.IsDefined((StationSetting)op):
                RefreshSoon();
                break;
            case 0xBB when r[2] <= 1: // microphone mute button
                _hs.MicMuted = r[2] == 1;
                PublishHeadset();
                break;
            case StationProtocol.Noise or StationProtocol.Transparency when WroteRecently:
                RefreshSoon();
                break;
            case StationProtocol.Noise when r[2] <= 2:
                WhileLoading(() => NoiseButton((NoiseMode)r[2]).IsChecked = true);
                _hs.Noise = (NoiseMode)r[2];
                if (_headsetSettled) SetByHandInGame(_session?.Noise, r[2]);
                PublishHeadset();
                break;
            case StationProtocol.Transparency when r[2] is >= 1 and <= 10:
                WhileLoading(() => TrSlider.Value = r[2]);
                _hs.Transparency = r[2];
                PublishHeadset();
                break;
        }
    }

    private Task _refreshing = Task.CompletedTask;
    private bool _refreshAgain;

    /// <summary>One full reading after a burst of events, and never one from before our own last write.</summary>
    private async void RefreshSoon(int ms = 250)
    {
        if (_refreshPlanned != null) return;
        var token = new object();
        _refreshPlanned = token;
        await Task.Delay(ms);
        while (!_exiting && _refreshPlanned == token && (WroteRecently || EditingEq)) await Task.Delay(200);
        if (_exiting || _refreshPlanned != token) return;
        _refreshPlanned = null;
        await RefreshStateAsync();
    }

    /// <summary>Right after the headset links, its settings still read as zero for a moment: look again a little later.</summary>
    private async void RefreshWhenLinked()
    {
        RefreshSoon();
        await Task.Delay(2000);
        if (!_exiting && _dev != null) RefreshSoon();
    }

    /// <summary>
    /// Read everything and show it. Done when a reading that began after this call is on screen: while one is under way,
    /// another follows it, for everybody who has asked meanwhile.
    /// </summary>
    internal Task RefreshStateAsync()
    {
        if (_refreshing.IsCompleted) return _refreshing = RefreshUntilDoneAsync();
        _refreshAgain = true;
        return _refreshing;
    }

    private async Task RefreshUntilDoneAsync()
    {
        do
        {
            _refreshAgain = false;
            await RefreshOnceAsync();
        } while (_refreshAgain && !_exiting);
    }

    private async Task RefreshOnceAsync()
    {
        var dev = _dev;
        if (_exiting || dev == null) return;
        try
        {
            int seq = _writeSeq;
            bool readOnly = dev.ReadOnlyReason != null;
            var s = await dev.ReadStateAsync();
            if (_exiting || _dev != dev || !s.Responding) return;
            if (seq != _writeSeq) { RefreshSoon(); return; }
            if (dev.ReadOnlyReason == null) _backup = HeadsetBackup.Keep(dev.ProductId, s, _backup) ?? _backup; // fills in what the headset couldn't tell while off
            ShowState(s);
            ShowBackup();
            ShowModelNotice(dev, s);
            _ = LookAtScreenAsync(); // this reading may have been the one that allows writing again
            if (readOnly && dev.ReadOnlyReason == null) await SettleDialAsync(s.SonarModeOn);
            await EndBlindTestAsync(); // if that failed before
        }
        catch (Exception e) { LogUnlessGone(e); }
    }

    // ---- Writing ------------------------------------------------------------------------------

    /// <summary>Send something to the base station; true when it went out. Failures are shown, not swallowed.</summary>
    private async Task<bool> RunDevice(Func<NovaProDevice, Task> action, bool save = true)
    {
        var d = _dev;
        if (_exiting || d == null) return false;
        _writeSeq++;
        _lastWrite = Clock;
        if (save) _toSave++;
        try
        {
            await action(d);
            _writeSeq++;
            _lastWrite = Clock;
            Notices.Remove("write");
            if (save) ScheduleSave();
            return true;
        }
        catch (Exception ex)
        {
            if (_exiting || _dev != d) return false; // it was unplugged: that is already on screen
            LogUnlessGone(ex);
            Notices.Show("write", NoticeKind.Error, ex is StationUnavailableException ? ex.Message
                : "The last change didn't reach the headset. If this keeps happening, unplug the base station's USB cable and plug it back in.",
                ("OK", () => Notices.Remove("write")));
            _eqShown = false;
            RefreshSoon(); // show what the headset really has
            return false;
        }
        finally { if (save) _toSave--; }
    }

    private int _toSave; // changes on their way to the headset that are to be kept

    /// <summary>Keep the settings after a power cut: one flash write once things are quiet, at most every 30 s.</summary>
    private void ScheduleSave()
    {
        if (_exiting) return;
        _saves.Changed(Clock);
        RestartSaveTimer();
    }

    private void RestartSaveTimer()
    {
        _saveTimer.Stop();
        if (GameHolds) return; // or the game's sound would be what is kept; goes on when that is over
        if (_saves.DueIn(Clock) is not { } due) return;
        _saveTimer.Interval = due + TimeSpan.FromMilliseconds(20);
        _saveTimer.Start();
    }

    private async Task SaveIfDueAsync()
    {
        _saveTimer.Stop();
        if (_saves.DueIn(Clock) is not { } due) return;
        if (due > TimeSpan.Zero) { RestartSaveTimer(); return; }
        if (GameHolds) return;
        if (_comparing || _blindTest || BeforeBlindTest != null) { ScheduleSave(); return; } // or "no EQ", or what was compared, would be what is kept
        if (BaseStation.Dragging) { ScheduleSave(); return; } // held still for a moment isn't let go
        _saves.Saved(Clock);
        SavedInGame();
        if (await RunDevice(d => d.SaveAsync(), save: false)) return;
        if (_dev != null) ScheduleSave(); // try again after the usual gap
        else _unsavedWhenGone = true; // the connection ended first
    }

    // ---- Sleep, Modern Standby S0ix, USB hotplug, and other Windows users -----------------------

    private const int WM_POWERBROADCAST = 0x0218;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int WM_DISPLAYCHANGE = 0x007E;
    internal const int PBT_APMSUSPEND = 0x0004;
    internal const int PBT_APMRESUMESUSPEND = 0x0007;
    internal const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    internal const int DBT_DEVNODES_CHANGED = 0x0007;
    internal const int DBT_DEVICEARRIVAL = 0x8000;
    internal const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 5;
    private static readonly Guid GuidDevInterfaceHid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private void RegisterNativeNotifications()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
        try
        {
            if (_suspendNotifyHandle == IntPtr.Zero)
                _suspendNotifyHandle = RegisterSuspendResumeNotification(hwnd, DEVICE_NOTIFY_WINDOW_HANDLE);
        }
        catch (EntryPointNotFoundException) { }
        try
        {
            if (_deviceNotifyHandle == IntPtr.Zero)
            {
                var filter = new DEV_BROADCAST_DEVICEINTERFACE
                {
                    dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                    dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                    dbcc_classguid = GuidDevInterfaceHid,
                };
                _deviceNotifyHandle = RegisterDeviceNotification(hwnd, ref filter, DEVICE_NOTIFY_WINDOW_HANDLE);
            }
        }
        catch (EntryPointNotFoundException) { }
    }

    internal bool HasSuspendResumeNotification => _suspendNotifyHandle != IntPtr.Zero;
    internal bool HasDeviceNotification => _deviceNotifyHandle != IntPtr.Zero;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        int code = unchecked((int)wParam.ToInt64());
        if (msg == WM_POWERBROADCAST) HandlePowerBroadcast(code);
        else if (msg == WM_DEVICECHANGE) HandleDeviceChange(code);
        else if (msg == WM_DISPLAYCHANGE) Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowTrayBattery); // perhaps another scale on the taskbar's screen
        return IntPtr.Zero;
    }

    /// <summary>Handles S3 and Modern Standby S0ix suspend/resume broadcasts without blocking the message loop.</summary>
    internal void HandlePowerBroadcast(int eventType)
    {
        if (eventType == PBT_APMSUSPEND)
            Dispatcher.BeginInvoke(() => _ = PauseAsync("The PC is going to sleep", PauseReason.Sleep));
        else if (eventType is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
            Dispatcher.BeginInvoke(() => _ = OnPowerResumeAsync());
    }

    /// <summary>Handles WM_DEVICECHANGE for instant USB replug/unplug detection (debounced across hub bursts).</summary>
    internal void HandleDeviceChange(int eventType)
    {
        if (_exiting || _paused) return;
        if (eventType is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE or DBT_DEVNODES_CHANGED)
        {
            _usbChangeDebounce.Stop();
            _usbChangeDebounce.Start();
        }
    }

    private void HandleUsbChange()
    {
        if (_exiting || _paused) return;
        if (_model != null) _ = WatchPortsAsync(force: true);
        else if (_dev == null && !_connecting) _ = ConnectAsync();
    }

    private void WatchSystem()
    {
        SystemEvents.PowerModeChanged += OnPowerMode;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void UnwatchSystem()
    {
        SystemEvents.PowerModeChanged -= OnPowerMode;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _usbChangeDebounce.Stop();
        if (_hwndSource != null) { _hwndSource.RemoveHook(WndProc); _hwndSource = null; }
        if (_suspendNotifyHandle != IntPtr.Zero) { UnregisterSuspendResumeNotification(_suspendNotifyHandle); _suspendNotifyHandle = IntPtr.Zero; }
        if (_deviceNotifyHandle != IntPtr.Zero) { UnregisterDeviceNotification(_deviceNotifyHandle); _deviceNotifyHandle = IntPtr.Zero; }
    }

    private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        // Never block SystemEvents with Dispatcher.Invoke: modal dialogs deadlock and Windows caps suspend at 2 s.
        if (e.Mode == PowerModes.Suspend) Dispatcher.BeginInvoke(() => _ = PauseAsync("The PC is going to sleep", PauseReason.Sleep));
        else if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(() => _ = OnPowerResumeAsync());
    }

    internal async Task OnPowerResumeAsync(int settleMs = 2000)
    {
        if (_exiting) return;
        if (_paused)
        {
            await ResumeAsync(settleMs, PauseReason.Sleep);
            return;
        }
        // Modern Standby S0ix can wake without a preceding suspend: probe any active headset or base station handle immediately.
        try
        {
            if (_model is { } m) await ProbeModelOnResumeAsync(m);
            else if (_dev is { } d) await d.ProbeOnResumeAsync();
        }
        catch (Exception e) { LogUnlessGone(e); }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.BeginInvoke(() => _ = PauseAsync("Another Windows user is using this PC"));
        else if (e.Reason is SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            Dispatcher.BeginInvoke(() => _ = ResumeAsync(500));
        else if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            Dispatcher.BeginInvoke(() => SetLocked(e.Reason == SessionSwitchReason.SessionLock));
    }

    private sealed record TeardownPlan(
        bool GiveMixDial,
        GameRestore? Back,
        AppSettings.EqBefore? Tried,
        double[]? Eq,
        bool Comparing,
        bool Save,
        bool GameEq,
        bool NeedsScreen,
        bool DarkScreen)
    {
        public bool HasWrite => Save || Comparing || Back != null || Tried != null;
        public bool HasWork => GiveMixDial || HasWrite || NeedsScreen;
    }

    /// <summary>Snapshot pending dial, EQ/game, and screen actions on the UI thread before letting go of the base station.</summary>
    private TeardownPlan PrepareTeardown(NovaProDevice dev, bool pcGoesOff)
    {
        bool giveMixDial = TakeMixDialForTeardown(dev);
        var back = BackFromGame();
        var eq = !GameHasEq && _hs.Station && (_eqDebounce.IsEnabled || _applyingEq) ? (double[])_gains.Clone() : null;
        bool comparing = _comparing && !GameHasEq, save = eq != null || _saves.Pending || _toSave > 0;
        if (_session is { Eq: not null, Live: false }) save = false; // a game's EQ that can't be put back now must not be what is kept
        if (_blindTest) eq = null;
        // Closed or asleep in the middle of a blind comparison, or it couldn't be undone yet: what was compared must be neither left nor saved.
        bool gameEq = _session is { Live: true, Eq: not null }; // then the user's own comes back anyway
        var tried = eq == null && !gameEq ? BeforeBlindTest : null;
        _eqDebounce.Stop();
        _comparing = false;
        bool hasWrite = save || comparing || back != null || tried != null;
        if (hasWrite)
        {
            _saves.Forget();
            _screen.MayHaveRedrawn();
            if (eq != null) _backup?.BeforeEqWrite(dev.ProductId);
        }
        var (needsScreen, darkScreen) = PrepareScreenTeardown(dev, pcGoesOff);
        return new(giveMixDial, back, tried, eq, comparing, save, gameEq, needsScreen, darkScreen);
    }

    private static async Task<(bool WroteOk, bool ScreenOk)> RunTeardownAsync(NovaProDevice dev, TeardownPlan plan, int budgetMs)
    {
        if (!plan.HasWork) return (false, false);
        using var cts = new CancellationTokenSource(budgetMs);
        var ct = cts.Token;
        bool wroteOk = false, screenOk = false;
        try
        {
            if (plan.GiveMixDial) await dev.SetDialAsync(false, ct).ConfigureAwait(false);
            if (plan.HasWrite)
            {
                if (plan.Back != null) await plan.Back.Send(dev, ct).ConfigureAwait(false);
                if (plan.Tried != null)
                {
                    await dev.SetCustomEqAsync(plan.Tried.Gains!, ct).ConfigureAwait(false);
                    if (plan.Tried.Slot is int slot and >= 0 and <= StationProtocol.LastSlot and not StationProtocol.CustomSlot)
                        await dev.SelectEqPresetAsync(slot, ct).ConfigureAwait(false);
                }
                if (plan.Eq != null) await dev.SetCustomEqAsync(plan.Eq, ct).ConfigureAwait(false);
                else if (plan.Comparing && plan.Tried == null) await dev.SelectEqPresetAsync(StationProtocol.CustomSlot, ct).ConfigureAwait(false);
                if (plan.Save) await dev.SaveAsync(ct).ConfigureAwait(false);
                wroteOk = true;
            }
            if (plan.NeedsScreen)
            {
                if (plan.DarkScreen) await dev.BlackScreenAsync(ct).ConfigureAwait(false);
                else await dev.GiveScreenBackAsync(ct).ConfigureAwait(false);
                screenOk = true;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (plan.NeedsScreen && !screenOk) App.Log("The base station didn't finish within the suspend budget.");
        }
        catch (Exception e) { LogUnlessGone(e); }
        return (wroteOk, screenOk);
    }

    private void CompleteTeardown(TeardownPlan plan, (bool WroteOk, bool ScreenOk) result)
    {
        if (result.WroteOk)
        {
            KeepComparing();
            if (plan.Back != null) GameIsBack(plan.Back);
            if (plan.Save) SavedInGame();
            if (!_blindTest && (plan.Tried != null || plan.Eq != null || plan.GameEq) && _settings.EqBeforeBlindTest != null)
            {
                _settings.EqBeforeBlindTest = null;
                _settings.Save();
            }
        }
        else if (plan.Save) _unsavedWhenGone = true; // there was no time: after waking up
        if (result.ScreenOk && plan.NeedsScreen && !plan.DarkScreen) ScreenCare.NoteBack();
    }

    /// <summary>Synchronous teardown for process exit / test calls, capped to one shared ~1.2 s budget.</summary>
    private void RunTeardownSync(NovaProDevice dev, bool pcGoesOff, int budgetMs = SleepTeardownBudgetMs)
    {
        var plan = PrepareTeardown(dev, pcGoesOff);
        if (!plan.HasWork) return;
        try
        {
            var work = Task.Run(() => RunTeardownAsync(dev, plan, budgetMs));
            _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            if (work.Wait(budgetMs + 150)) { CompleteTeardown(plan, work.Result); return; }
            App.Log("The base station didn't answer within the teardown budget.");
            CompleteTeardown(plan, (false, false));
        }
        catch (AggregateException e) { LogUnlessGone(e.GetBaseException()); }
    }

    /// <summary>Async sleep/session pause: never blocks SystemEvents or the UI thread, shares a ~1.2 s teardown budget.</summary>
    internal async Task PauseAsync(string why, PauseReason reason = PauseReason.OtherUser, int budgetMs = SleepTeardownBudgetMs)
    {
        _pausedFor |= reason;
        if (_exiting || _paused) return;
        _paused = true;
        _resumeSeq++;
        var dev = _dev;
        _dev = null;
        TeardownPlan? plan = dev != null ? PrepareTeardown(dev, pcGoesOff: reason == PauseReason.Sleep) : null;
        LeaveModel();
        ShowDisconnected(why, dot: "Warn");
        StopBridge();
        RunVoice();
        if (dev == null) return;
        var task = FinishPauseAsync(dev, plan!, budgetMs);
        _pauseTask = task;
        await task;
    }

    private async Task FinishPauseAsync(NovaProDevice dev, TeardownPlan plan, int budgetMs)
    {
        try
        {
            var result = await Task.Run(() => RunTeardownAsync(dev, plan, budgetMs));
            if (!_exiting) CompleteTeardown(plan, result);
        }
        finally { dev.Dispose(); }
    }

    /// <summary>Let go of the headset, the volume keys and the pipe, so another user's BaseDeck can have them.</summary>
    internal void Pause(string why, PauseReason reason = PauseReason.OtherUser)
    {
        _pausedFor |= reason;
        if (_exiting || _paused) return;
        _paused = true;
        _resumeSeq++;
        if (_dev is { } dev)
        {
            _dev = null;
            RunTeardownSync(dev, pcGoesOff: reason == PauseReason.Sleep);
            dev.Dispose();
        }
        LeaveModel();
        ShowDisconnected(why, dot: "Warn");
        StopBridge();
        RunVoice();
    }

    internal async Task ResumeAsync(int settleMs, PauseReason reason = PauseReason.OtherUser)
    {
        _pausedFor &= ~reason;
        if (reason == PauseReason.Sleep) _wasAbsent = true; // it may have restarted
        // The PC can wake up with another user at it.
        if (_exiting || !_paused || _pausedFor != PauseReason.None) return;
        int seq = ++_resumeSeq;
        // Clear "The PC is going to sleep" immediately on wake and avoid Amber -> Red -> Green flashes while USB enumerates.
        ShowConnection("Warn", "Reconnecting…");
        if (reason == PauseReason.Sleep) _wakingUntil = Clock + TimeSpan.FromSeconds(4);
        await _pauseTask;
        if (_exiting || !_paused || _pausedFor != PauseReason.None || seq != _resumeSeq) return;
        if (settleMs > 0) await Task.Delay(settleMs); // USB devices take a moment to come back
        if (_exiting || !_paused || _pausedFor != PauseReason.None || seq != _resumeSeq) return;
        _paused = false;
        StartBridge();
        RunVoice();
        await ConnectAsync();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public char dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterSuspendResumeNotification(IntPtr hRecipient, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterSuspendResumeNotification(IntPtr handle);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterDeviceNotification(IntPtr handle);
}

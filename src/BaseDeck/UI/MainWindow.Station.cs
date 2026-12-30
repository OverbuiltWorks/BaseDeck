using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using BaseDeck.Device;

namespace BaseDeck.UI;

// The base station's own settings, and turning its screen off while nobody is there.
public partial class MainWindow
{
    private Dictionary<StationSetting, int> _station = new(); // as last read or written
    private StreamMix? _streamMix;
    private readonly Dictionary<StationSetting, int> _stationWanted = new();
    private (int? Main, int? Aux, int? Mic) _mixWanted;
    private LatestWriter? _stationWriter, _mixWriter;

    private readonly ScreenCare _screen = new();
    private GameControllers? _controllers;
    private readonly DispatcherTimer _screenTimer = new();
    private bool _screenBusy;
    private (int, int?, bool, bool) _powerShown;

    private void StartStation()
    {
        _screen.SetMinutes(_settings.ScreenOffMinutes = ScreenCare.Nearest(_settings.ScreenOffMinutes));
        _screenTimer.Tick += (_, _) => _ = LookAtScreenAsync();
        BaseStation.AwayChosen += SetScreenOff;
        BaseStation.Chosen += ChangeStation;
        BaseStation.MixChosen += ChangeMix;
        ShowStation();
        ShowScreenCare();
    }

    private void StopStation() => _screenTimer.Stop();

    /// <summary>The window can't be closed for good while something needs it running.</summary>
    internal bool NeededInTray => _settings.VolumeBridge || _settings.ScreenOffMinutes > 0 || _settings.Voice.On || _settings.Games.Any(g => g.On)
        || _settings.LowBatteryAlert || _settings.MixDial || _mix != 0 || _hotkeys?.Any == true;

    // ---- Settings -------------------------------------------------------------------------------

    private void ShowStation(DeviceState? read = null)
    {
        if (read != null)
        {
            // What isn't in this reading, because the headset is off or a reply was lost, is still as it was.
            foreach (var (which, value) in read.Station) if (!_stationWanted.ContainsKey(which)) _station[which] = value;
            if (_mixWanted == default) _streamMix = read.StreamMix ?? _streamMix;
        }
        // Without a backup nothing here may change, or the changed value would be kept as the old one.
        BaseStation.Show(_station, _streamMix, _dev is { ReadOnlyReason: null } && _hs.Station && _backup != null, _headsetOn);
    }

    private void ForgetStation()
    {
        _screenTimer.Stop();
        _station.Clear();
        _streamMix = null;
        _stationWanted.Clear();
        _mixWanted = default;
    }

    private void ChangeStation(StationSetting which, int value)
    {
        _stationWanted[which] = value;
        (_stationWriter ??= new LatestWriter(_ => WriteStationAsync())).Post(0);
    }

    private async Task WriteStationAsync()
    {
        // While one is on its way a slider moves on, so take what is wanted now.
        while (_stationWanted.Count > 0)
        {
            var (which, value) = _stationWanted.First();
            if (_station.TryGetValue(which, out int now) && now != value && await RunDevice(d => d.SetStationAsync(which, value))) _station[which] = value;
            else if (_dev == null) { _stationWanted.Clear(); return; }
            if (_stationWanted.TryGetValue(which, out int newest) && newest == value) _stationWanted.Remove(which);
        }
        ShowStation();
    }

    private void ChangeMix(int? main, int? aux, int? mic)
    {
        _mixWanted = (main ?? _mixWanted.Main, aux ?? _mixWanted.Aux, mic ?? _mixWanted.Mic);
        (_mixWriter ??= new LatestWriter(_ => WriteMixAsync())).Post(0);
    }

    private async Task WriteMixAsync()
    {
        var w = _mixWanted;
        if (w == default) return;
        bool changed = false;
        StreamMix? now = null;
        if (await RunDevice(async d => { now = await d.SetStreamMixAsync(w.Main, w.Aux, w.Mic); changed = now != _streamMix; }, save: false))
        {
            _streamMix = now;
            if (changed) ScheduleSave();
        }
        if (_mixWanted == w) { _mixWanted = default; ShowStation(); }
    }

    // ---- The screen -----------------------------------------------------------------------------

    private void SetScreenOff(int minutes)
    {
        _settings.ScreenOffMinutes = minutes;
        _settings.Save();
        _screen.SetMinutes(minutes);
        ShowScreenCare();
        UpdateExitButton();
        _ = LookAtScreenAsync();
    }

    private void ShowScreenCare()
    {
        string note = _settings.ScreenOffMinutes switch
        {
            _ when _dev is { ReadOnlyReason: null, HasScreen: false } => "Not supported on this base station.",
            _ when _dev is { ReadOnlyReason: not null } && _hs.Station => "BaseDeck only reads from this base station, so it can't control the screen.",
            <= 0 => "The OLED screen stays lit all day and can burn in over time. Turn this on to blank it automatically while BaseDeck is running.",
            _ when _ggRunning == true => "Paused while SteelSeries GG is running, since GG also draws on the screen.",
            _ when _screen.Refused => "The base station didn't turn its screen off. BaseDeck will try again next time you're away.",
            _ => "Also blanks the screen when Windows is locked and while the PC sleeps" + (_startsAtSignIn ? " or is shut down. "
                    : ". When the PC shuts down, the screen stays on because BaseDeck doesn't start at sign-in and wouldn't be able to turn it back on. ")
                + "Pressing a key, moving the mouse, using an Xbox controller, turning the dial, or powering on the headset wakes it. "
                + "Videos and non-Xbox controllers don't count as activity unless the app is added on the Games page.",
        };
        BaseStation.ShowAway(_settings.ScreenOffMinutes, note);
        ShowWelcomeState();
    }

    /// <summary>A base station has answered. After a crash, sleep or a restart its screen may still be dark.</summary>
    private void ScreenConnected()
    {
        _screen.Connected(ScreenCare.LeftDark);
        ShowScreenCare();
        _ = LookAtScreenAsync();
    }

    /// <summary>Someone used the headset or the base station.</summary>
    private void ScreenTouched()
    {
        _screen.Touched(Clock);
        if (!_screen.OwnScreen) _ = LookAtScreenAsync();
    }

    /// <summary>Events that mean someone is there: dial, buttons, menu. Not the battery's or the radio's own.</summary>
    private void ScreenSaw(byte opcode)
    {
        bool someone = Enum.IsDefined((StationSetting)opcode) || opcode is StationProtocol.Volume or StationProtocol.Gain or StationProtocol.EqSlot or 0x31
            or StationProtocol.MicVolume or StationProtocol.Sidetone or StationProtocol.Mix or StationProtocol.Transparency or StationProtocol.Noise
            or StationProtocol.MicLed or StationProtocol.AutoOff or 0x45 or 0xBB; // the game/chat dial, the microphone button
        if (someone && !WroteRecently) ScreenTouched();
        else if (opcode == 0xB5) ScreenRedrawn(); // the radio or Bluetooth, like a phone that comes and goes
    }

    private void ScreenRedrawn()
    {
        if (!_screen.Dark) return;
        _screen.MayHaveRedrawn();
        _ = LookAtScreenAsync();
    }

    /// <summary>The headset came on, or a battery level changed: the base station shows both on its screen.</summary>
    private void ScreenPower(int battery, int? spare, bool online, bool charging)
    {
        var now = (battery, spare, online, charging);
        if (now == _powerShown) return;
        bool cameOn = online && !_powerShown.Item3;
        _powerShown = now;
        if (_connecting) return;
        if (cameOn) ScreenTouched(); else ScreenRedrawn();
    }

    internal void SetLocked(bool locked)
    {
        _screen.Locked = locked;
        if (!locked) _screen.Touched(Clock);
        _ = LookAtScreenAsync();
    }

    /// <summary>Since somebody last did something on this PC that can be noticed.</summary>
    private TimeSpan PcIdle()
    {
        if (_screen.After == null) return TimeSpan.Zero; // never dark: nothing to find out
        var idle = _services.PcIdle();
        if (_screen.Locked) return idle; // nobody plays then
        if (_games.Active != null) return TimeSpan.Zero;
        var played = Clock - (_controllers ??= new(_services.Controller)).Used(Clock);
        return played < idle ? played.Value : idle;
    }

    /// <summary>Turn the screen off or give it back, if it is time to, and plan the next look.</summary>
    private async Task LookAtScreenAsync()
    {
        if (_screenBusy) return; // it looks again before it ends
        _screenBusy = true;
        bool did = false;
        try
        {
            while (!_exiting && !_paused && _dev is { ReadOnlyReason: null, HasScreen: true } dev)
            {
                ScreenCare.Step Look() => _screen.Look(Clock, PcIdle(), _ggRunning == true);
                var step = Look();
                if (step == ScreenCare.Step.None) break;
                did = true;
                if (step == ScreenCare.Step.GoDark)
                {
                    await CheckGgAsync(); // it may have started since the last look
                    if (_dev != dev || _paused || Look() != step) continue;
                }
                try
                {
                    if (step == ScreenCare.Step.GoDark) { ScreenCare.NoteDark(); await dev.BlackScreenAsync(); }
                    else await dev.GiveScreenBackAsync();
                    if (_dev != dev) continue;
                    if (step == ScreenCare.Step.GiveBack) { ScreenCare.NoteBack(); Notices.Remove("screen"); }
                    _screen.Done(step);
                }
                catch (Exception e)
                {
                    if (_dev != dev) continue; // unplugged
                    App.Log(e); // also an I/O error: here it is the only trace of what went wrong
                    _screen.Failed(step, Clock);
                    if (step == ScreenCare.Step.GiveBack)
                        Notices.Show("screen", NoticeKind.Warning, "Couldn't turn the base station screen back on yet. BaseDeck will keep retrying, or you can unplug and reconnect the USB cable.");
                }
            }
        }
        finally { _screenBusy = false; }
        PlanLook();
        if (did && !_exiting) ShowScreenCare();
    }

    private void PlanLook()
    {
        _screenTimer.Stop();
        if (_exiting || _paused || _dev is not { ReadOnlyReason: null, HasScreen: true }) return;
        if (_screen.NextLook(Clock, PcIdle(), _ggRunning == true) is not { } next) return;
        _screenTimer.Interval = _screen.Soon(next, _controllers?.Any == true);
        _screenTimer.Start();
    }

    /// <summary>Decides whether the base station screen should be turned off or restored before teardown.</summary>
    private (bool NeedsScreen, bool Dark) PrepareScreenTeardown(NovaProDevice dev, bool pcGoesOff)
    {
        _screenTimer.Stop();
        if (dev is not { ReadOnlyReason: null, HasScreen: true }) return (false, false);
        bool dark = pcGoesOff && _screen.After != null && !GgRunsNow();
        if (!_screenBusy && (dark ? _screen.Dark : _screen.OwnScreen && !ScreenCare.LeftDark)) return (false, false);
        if (dark)
        {
            try { ScreenCare.NoteDark(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
        }
        return (true, dark);
    }

    private bool GgRunsNow()
    {
        try { return _services.GgRunning(); }
        catch (Exception e) { App.Log(e); return true; }
    }
}

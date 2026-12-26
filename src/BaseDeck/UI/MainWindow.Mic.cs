using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using BaseDeck.Sound;
using Forms = System.Windows.Forms;

namespace BaseDeck.UI;

// Microphone processing: keeps it running while the switch is on, on any page and in the tray, and tells when it can't.
public partial class MainWindow
{
    private VoiceEngine? _voice;
    private HearYourself? _hearYourself;
    /// <summary>A slider sends many changes; the file needs only the last.</summary>
    private readonly DispatcherTimer _voiceSave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    /// <summary>A short gap, such as a device that comes back at once, needs no message.</summary>
    private readonly DispatcherTimer _voiceSilent = new();
    /// <summary>Somebody counts on it: it worked, or was left on the last time. And: it did work since the start.</summary>
    private bool _voiceExpected, _voiceRan;

    internal VoiceEngine? VoiceEngine => _voice;

    private void StartMic()
    {
        var prefs = _settings.Voice;
        prefs.Clean();
        _voiceExpected = prefs.On;
        _voiceSilent.Interval = TimeSpan.FromSeconds(8) * _services.VoiceHurry;
        _voice = new VoiceEngine(_services.Voice) { Hurry = _services.VoiceHurry };
        _hearYourself = new HearYourself(_services.Voice);
        _voice.Changed += () => Dispatcher.BeginInvoke(ShowVoice);
        _hearYourself.Changed += () => Dispatcher.BeginInvoke(() => { if (!_exiting) PageMic.ShowTest(); });
        _voiceSave.Tick += (_, _) => { _voiceSave.Stop(); _settings.Save(); };
        _voiceSilent.Tick += (_, _) => TellVoiceStopped();
        _services.Audio.DevicesChanged += OnVoiceDevices;
        _services.Audio.DefaultOutputChanged += OnVoiceDefault;
        StateChanged += (_, _) => PageMic.SetLive();
        PageShown += ShowVoiceNotice;
        PageMic.StartRequested += () => StartupCheck.IsChecked = true;
        PageMic.Connect(prefs, _voice, _hearYourself, _services.Voice, OnVoiceSound, OnVoiceRoute, () =>
        {
            ShowPage(TabHeadset);
            UpdateLayout();
            if (_shownModel != null) { PageModel.FocusPrimary(TabHeadset); return; }
            St0.BringIntoView(); // in a small window the microphone is below the edge
            MicSlider.Focus();
        }, OpenLink);
        RunVoice();
    }

    private void StopMic()
    {
        if (_voice == null) return;
        PageMic.Disconnect();
        _services.Audio.DevicesChanged -= OnVoiceDevices;
        _services.Audio.DefaultOutputChanged -= OnVoiceDefault;
        _voiceSilent.Stop();
        if (_voiceSave.IsEnabled) { _voiceSave.Stop(); _settings.Save(); }
        _voice.Dispose();
        _hearYourself?.Dispose();
    }

    /// <summary>On or off as chosen; off during sleep and while another Windows user is at the PC.</summary>
    private void RunVoice()
    {
        if (_voice == null || _exiting) return;
        if (_settings.Voice.On && !_paused) _voice.Start(_settings.Voice.Microphone, _settings.Voice.Output, new VoiceSettings(_settings.Voice));
        else _voice.Stop();
        if (_paused) _hearYourself?.Forget();
    }

    private void OnVoiceSound()
    {
        _voice?.Use(new VoiceSettings(_settings.Voice));
        _voiceSave.Stop();
        _voiceSave.Start();
    }

    private void OnVoiceRoute()
    {
        if (_settings.Voice.On) _settings.Voice.Used = true;
        _voiceExpected = false;
        _settings.Save();
        RunVoice();
        UpdateExitButton();
    }

    private void ToggleVoice()
    {
        _settings.Voice.On = !_settings.Voice.On;
        OnVoiceRoute();
    }

    private void OnVoiceDevices() => Dispatcher.BeginInvoke(() =>
    {
        if (_exiting) return;
        _voice?.DevicesChanged();
        ShowVoiceDevices();
    });

    /// <summary>Another default output: the page may have asked for just that.</summary>
    private void OnVoiceDefault(string? id) => Dispatcher.BeginInvoke(ShowVoiceDevices);

    private async void ShowVoiceDevices()
    {
        // Windows sends a handful of these for one device.
        if (_exiting || _voiceDevicesPlanned) return;
        _voiceDevicesPlanned = true;
        await Task.Delay(400);
        _voiceDevicesPlanned = false;
        if (!_exiting) PageMic.DevicesChanged();
    }
    private bool _voiceDevicesPlanned;

    /// <summary>Why the headset's microphone gives no sound although it is there, or null.</summary>
    private string? WhyVoiceSilent => _dev == null || !_hs.Station ? null
        : _hs.HeadsetOn == false ? "the headset is off" : _micMuted ? "your microphone is muted on the Headset page" : _headsetOn && _hs.MicMuted == true ? "your microphone is muted with the button on the headset" : null;

    private void ShowVoice()
    {
        if (_exiting || _voice == null) return;
        PageMic.ShowHeadset(WhyVoiceSilent);
        PageMic.ShowState();
        ShowVoiceNotice();
        ShowTrayText();
        if (_voice.State is VoiceState.On or VoiceState.Off)
        {
            _voiceSilent.Stop();
            if (_voice.State == VoiceState.On) _voiceExpected = _voiceRan = true;
        }
        else if (_voiceExpected && !_voiceSilent.IsEnabled) _voiceSilent.Start();
    }

    private bool VoiceNeedsHelp => _voice is { } v && (v.Plain || v.State is not (VoiceState.On or VoiceState.Off or VoiceState.Starting));

    /// <summary>On the other pages, a message says what the Microphone page says itself.</summary>
    private void ShowVoiceNotice()
    {
        if (_voice == null || !VoiceNeedsHelp || TabMic.IsChecked == true) { Notices.Remove("voice"); return; }
        Notices.Show("voice", NoticeKind.Warning, "Your voice for other programs: " + MicPage.Describe(_voice, _settings.Voice).Text, ("Show", () => ShowPage(TabMic)), ("Switch it off", ToggleVoice));
    }

    /// <summary>The others hear nothing, and nobody may be looking at this window.</summary>
    private void TellVoiceStopped()
    {
        _voiceSilent.Stop();
        _voiceExpected = false; // once, until it has worked again
        if (_voice == null || !VoiceNeedsHelp || IsActive) return;
        if (_voice.State == VoiceState.NoMicrophone && !_voiceRan) return; // the PC was started without the headset
        VoiceAlarm = MicPage.Describe(_voice, _settings.Voice).Text;
        Warn("Others can't hear you", VoiceAlarm);
    }
    /// <summary>What the last balloon said, for the tests.</summary>
    internal string? VoiceAlarm { get; private set; }

    /// <summary>For the tray icon's text: one more line, or nothing.</summary>
    private string VoiceTrayText() => _voice?.State switch
    {
        null or VoiceState.Off => "",
        VoiceState.On when _voice.Plain => "\nVoice on, not processed",
        VoiceState.On => "\nVoice processing on",
        _ => "\nVoice processing waiting",
    };

    private void OpenLink(string link)
    {
        if (_services.OpenLink(link)) return;
        Notices.Show("link", NoticeKind.Warning, $"Windows couldn't open {link}. Open it by hand.", ("OK", () => Notices.Remove("link")));
    }

    internal static bool OpenWithWindows(string link)
    {
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { App.Log(e); return false; }
    }
}

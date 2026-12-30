using BaseDeck.Device;
using BaseDeck.Input;

namespace BaseDeck.UI;

// Global hotkeys: what each of them does, and the short message that says so while another program is in front.
public partial class MainWindow
{
    private const int MixStep = 10;
    private HotkeySet? _hotkeys;

    private void StartHotkeys()
    {
        try { _hotkeys = new HotkeySet(_services.Hotkeys(), _settings.Hotkeys); }
        catch (Exception e) { App.Log(e); HotkeysCard.Visibility = System.Windows.Visibility.Collapsed; return; }
        _hotkeys.Pressed += OnHotkey;
        HotkeysCard.Connect(_hotkeys, () => { _settings.Save(); UpdateExitButton(); });
    }

    private void StopHotkeys()
    {
        HotkeysCard.Disconnect();
        _hotkeys?.Dispose();
        _hotkeys = null;
    }

    /// <summary>Says what a hotkey did. Replaced in tests, which show nothing on the screen.</summary>
    internal Action<string, string> HotkeyTold;

    internal void OnHotkey(HotkeyAction action)
    {
        if (_exiting || _paused) return;
        var (title, text) = action switch
        {
            HotkeyAction.NextPreset => ("EQ preset", CyclePreset(1)),
            HotkeyAction.PreviousPreset => ("EQ preset", CyclePreset(-1)),
            HotkeyAction.MicMute => ("Microphone", MuteByHotkey()),
            HotkeyAction.NoiseControl => ("Noise control", SwitchNoise()),
            HotkeyAction.MixToGame => ("Game/chat mix", StepMix(-MixStep)),
            _ => ("Game/chat mix", StepMix(MixStep)),
        };
        HotkeyTold(title, text);
    }

    private const string OnlyWireless = "Only works with the Arctis Nova Pro Wireless.";

    /// <summary>Why the base station can't be told anything now, or null.</summary>
    private string? WhyNoStation => _shownModel != null ? OnlyWireless : _dev == null || !_hs.Station ? "The base station isn't connected." : _dev.ReadOnlyReason != null ? "The base station is read-only." : null;

    /// <summary>Through the favorites, or all presets while there are fewer than two.</summary>
    private string CyclePreset(int by)
    {
        if (WhyNoStation is string why) return why;
        if (_blindTest) return "Not during a blind test.";
        var list = _presets.Where(p => p.IsFavorite).ToList();
        if (list.Count < 2) list = _presets;
        if (list.Count == 0) return "There are no presets.";
        int at = _current is { } now && Again(now) is { } same ? list.IndexOf(same) : -1;
        var next = list[at < 0 ? by > 0 ? 0 : list.Count - 1 : (at + by + list.Count) % list.Count];
        Play(next);
        return next.Name;
    }

    private string MuteByHotkey()
    {
        if (_micLevel.Muted == null) return "Windows doesn't list the headset's microphone.";
        ShowMicMuted(); // another program may have changed it
        if (MutedOnHeadset && !_micMuted) return "Muted on the headset. Press its mute button to unmute.";
        ToggleMicMute();
        return MicIsMuted ? MutedOnHeadset ? "Still muted on the headset." : "Muted" : "On";
    }

    private string SwitchNoise()
    {
        if (WhyNoStation is string why) return why;
        if (!_headsetOn) return "Turn the headset on first.";
        var next = NcAnc.IsChecked == true ? NoiseMode.Transparency : NoiseMode.Anc;
        NoiseButton(next).IsChecked = true;
        return next == NoiseMode.Anc ? "Noise canceling" : "Transparency";
    }

    private string StepMix(int by)
    {
        // To the next full step, also from a position in between that the slider or the dial has left.
        int next = by > 0 ? (int)Math.Floor(_mix / (double)MixStep) * MixStep + MixStep : (int)Math.Ceiling(_mix / (double)MixStep) * MixStep - MixStep;
        MoveMix(Math.Clamp(next, -100, 100));
        return _mix == 0 ? "Balanced" : _mix > 0 ? $"{_mix}% toward chat" : $"{-_mix}% toward game";
    }
}

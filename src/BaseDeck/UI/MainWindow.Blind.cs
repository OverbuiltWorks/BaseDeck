using System.Windows;
using BaseDeck.Device;
using BaseDeck.Eq;

namespace BaseDeck.UI;

// The blind comparison: two EQs on the headset itself, and afterwards everything as it was.
public partial class MainWindow
{
    /// <summary>The Custom slot holds an EQ that is only being tried: don't show it, keep it or change it.</summary>
    private bool _blindTest;
    private bool _endingBlindTest;
    private int _blindTries; // to put the EQ back, in a row

    /// <summary>What played before a comparison, while the base station may still hold what was compared.</summary>
    private AppSettings.EqBefore? BeforeBlindTest => _settings.EqBeforeBlindTest is { Gains.Length: HardwareEq.BandCount } b ? b : null;

    private async void OnBlind(object sender, RoutedEventArgs e) => await BlindAsync(w => w.ShowDialog());

    /// <param name="show">Shows the window until it is closed.</param>
    internal async Task BlindAsync(Action<BlindWindow> show)
    {
        if (_blindTest) return;
        string? no = _dev is not { ReadOnlyReason: null } || !_hs.Station || !_eqShown ? "The blind comparison plays on the headset itself, so it needs one that is connected."
            : !_headsetOn ? "Switch the headset on first." : !HeadsetIsOutput() ? "Choose the headset as Windows' sound output first. The comparison plays there." : null;
        if (no != null) { Notices.Show("blind", NoticeKind.Info, no, ("OK", () => Notices.Remove("blind"))); return; }
        Notices.Remove("blind");
        while (_gameBusy || _endingBlindTest) await Task.Delay(20); // a game's sound is just being set, or the last comparison cleared away
        if (_blindTest || _exiting || _dev == null) return;
        if (_comparing) await CompareAsync(false);
        if (_eqDebounce.IsEnabled)
        {
            _eqDebounce.Stop();
            await ApplyEqAsync();
            while (_gameBusy) await Task.Delay(20);
        }

        var choices = new List<BlindChoice> { new("No EQ", new double[HardwareEq.BandCount], null) };
        if (_current == null || PresetTitle.Text != _current.Name)
        {
            if (_gains.Any(g => g != 0)) choices.Add(new("What is set now", (double[])_gains.Clone(), null));
        }
        choices.AddRange(_presets.OrderByDescending(p => p == _current).Select(p => new BlindChoice(p.Name, p.HardwareGains, p.Key)));
        int first = choices.Count > 1 ? 1 : 0;

        // Still there from the last time: then that is what goes back.
        _settings.EqBeforeBlindTest = BeforeBlindTest ?? new() { Gains = (double[])_gains.Clone(), Slot = _soundSlot };
        _settings.Save(); // if this program or the PC stops in between, the next connection puts it back
        _blindTest = true;
        RefreshFlyout(); // no favourites meanwhile
        BlindWindow window;
        try
        {
            window = new BlindWindow(choices, first, 0, g => RunDevice(d => d.SetCustomEqAsync(g), save: false), _services.LoopPlayer, _services.BlindFade) { Owner = IsVisible ? this : null };
            show(window);
        }
        finally { _blindTest = false; }
        if (_exiting) return;
        RefreshFlyout();
        _blindTries = 0;
        await EndBlindTestAsync();
        if (window.Use is { } use)
        {
            if (use.PresetKey == null) { if (use.Gains.All(g => g == 0)) OnFlat(this, new()); else if (_soundSlot != StationProtocol.CustomSlot) await ApplyEqAsync(); }
            else if (_presets.FirstOrDefault(p => p.Key == use.PresetKey) is { } p) Play(p);
        }
    }

    private bool HeadsetIsOutput()
    {
        using var output = _services.Audio.FindHeadsetOutput();
        return output != null && _services.Audio.IsDefaultOutput(output.Id);
    }

    /// <summary>
    /// Puts back what played before the comparison, also after one that was cut short. When it fails, the reading that
    /// follows comes here again, three times in a row at most, and then the battery's poll and the next connection do.
    /// </summary>
    private async Task EndBlindTestAsync()
    {
        if (_blindTest || _endingBlindTest || _settings.EqBeforeBlindTest is not { Gains: { } gains } before || _dev is not { ReadOnlyReason: null }) return;
        if (EditingEq || _blindTries >= 3) return; // what the user is choosing right now replaces it
        _endingBlindTest = true;
        int seq = _presetSelectionSeq;
        try
        {
            if (gains.Length == HardwareEq.BandCount)
            {
                _blindTries++;
                int? slot;
                do
                {
                    slot = before.Slot;
                    if (!await RunDevice(async d =>
                        {
                            await d.SetCustomEqAsync(gains);
                            if (seq == _presetSelectionSeq && slot is int s and >= 0 and <= StationProtocol.LastSlot and not StationProtocol.CustomSlot) await d.SelectEqPresetAsync(s);
                        }, save: false)) return;
                } while (slot != before.Slot); // another sound mode was chosen meanwhile
            }
        }
        finally { _endingBlindTest = false; }
        _blindTries = 0;
        if (_settings.EqBeforeBlindTest == before)
        {
            _settings.EqBeforeBlindTest = null;
            _settings.Save();
        }
        if (seq == _presetSelectionSeq) // otherwise something newer is shown, and on its way
        {
            if (gains.Length == HardwareEq.BandCount) ShowStationEq(gains);
            ShowSoundMode(before.Slot);
        }
        StartSync(); // a game may have started or ended meanwhile
    }

    /// <summary>The user has chosen a sound since the comparison, and that stays.</summary>
    private void ForgetBlindTest()
    {
        if (_blindTest || _settings.EqBeforeBlindTest == null) return;
        _settings.EqBeforeBlindTest = null;
        _settings.Save();
        StartSync(); // games waited for this
    }
}

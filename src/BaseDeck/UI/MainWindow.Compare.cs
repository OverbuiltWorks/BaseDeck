using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BaseDeck.Device;

namespace BaseDeck.UI;

// Trying out EQs: undo, redo, and comparing with no EQ.
public partial class MainWindow
{
    private EqHistory _history = new();
    private bool _comparing;

    /// <summary>In the settings, so that "no EQ" isn't left on when the cable is pulled or BaseDeck ends in the middle.</summary>
    private void KeepComparing()
    {
        if (_settings.ComparingWithoutEq == _comparing) return;
        _settings.ComparingWithoutEq = _comparing;
        _settings.Save();
    }

    private EqMoment Moment => new((double[])_gains.Clone(), _current, PresetTitle.Text);

    private void BeforeEqChange(int band = -1)
    {
        _history.Before(Moment, band);
        ShowHistory();
    }

    private void ShowHistory()
    {
        if (_history.CanRedo) RedoBtn.IsEnabled = true; // first, so that it can take over the keyboard
        UndoBtn.Switch(_history.CanUndo, RedoBtn);
        RedoBtn.Switch(_history.CanRedo, UndoBtn);
        CompareBtn.IsEnabled = _dev is { ReadOnlyReason: null } && _hs.Station && (_comparing || _soundSlot == StationProtocol.CustomSlot);
        CompareBtn.Content = _comparing ? "Back to your EQ" : "Hear it without EQ";
    }

    private void OnUndo(object sender, RoutedEventArgs e) => GoTo(_history.Undo(Moment));
    private void OnRedo(object sender, RoutedEventArgs e) => GoTo(_history.Redo(Moment));

    private void GoTo(EqMoment? m)
    {
        if (m != null)
        {
            ShowMoment(m);
            ScheduleEqApply();
        }
        ShowHistory();
    }

    private void ShowMoment(EqMoment m)
    {
        _presetSelectionSeq++;
        // The user's presets are read anew after every change to them, so look for the same one, not the same object. It may have another name now.
        _current = m.Preset is { } then ? Again(then) : null;
        string title = _current != null && m.Title.StartsWith(m.Preset!.Name, StringComparison.Ordinal) ? _current.Name + m.Title[m.Preset.Name.Length..] : m.Title;
        bool was = _loading;
        _loading = true;
        PresetList.SelectedItem = _current;
        _loading = was;
        SetGains(m.Gains, _current?.Parametric);
        ShowPresetHeader(_current, title);
    }

    /// <summary>
    /// Plays the base station's flat setting and back. Only the choice changes: the curve stays in the Custom slot,
    /// and nothing is written to flash.
    /// </summary>
    private async void OnCompare(object sender, RoutedEventArgs e) => await CompareAsync(!_comparing);

    internal async Task CompareAsync(bool flat)
    {
        if (flat == _comparing || _dev == null) return;
        if (flat && _eqDebounce.IsEnabled) { _eqDebounce.Stop(); await ApplyEqAsync(); } // the curve on screen is the one to compare
        while (_applyingEq && !_exiting) await Task.Delay(20); // also when it is still on its way
        if (flat == _comparing || _dev == null) return;
        _soundChoice++;
        _comparing = flat;
        int slot = flat ? 0 : StationProtocol.CustomSlot;
        ShowSoundMode(slot);
        if (await RunDevice(d => d.SelectEqPresetAsync(slot), save: false) || flat) return;
        _settings.ComparingWithoutEq = true; // the headset still plays without EQ: that ends at the next connection
        _settings.Save();
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (_welcome != null) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is (>= Key.D1 and <= Key.D5) or (>= Key.NumPad1 and <= Key.NumPad5))
        {
            int idx = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
            var pages = Pages;
            if (idx >= 0 && idx < pages.Length) { ShowPage(pages[idx].Tab); e.Handled = true; }
            return;
        }
        if (!PageHeadset.IsVisible) return; // these are all about the EQ controls: nothing may change where it can't be seen
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Escape && Search.IsKeyboardFocused && Search.Text.Length > 0) Search.Text = "";
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z && Keyboard.FocusedElement is not TextBox) OnRedo(this, e);
        else if (Keyboard.Modifiers != ModifierKeys.Control) return;
        else if (e.Key == Key.F) { Search.Focus(); Search.SelectAll(); }
        else if (e.Key == Key.S) OnSaveMine(this, e);
        else if (e.Key == Key.Z && Keyboard.FocusedElement is not TextBox) OnUndo(this, e);
        else if (e.Key == Key.Y && Keyboard.FocusedElement is not TextBox) OnRedo(this, e);
        else return;
        e.Handled = true;
    }
}

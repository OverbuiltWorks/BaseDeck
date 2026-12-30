using System.Windows;
using System.Windows.Controls;
using BaseDeck.Device;

namespace BaseDeck.UI;

// The first launch.
public partial class MainWindow
{
    private WelcomePage? _welcome;
    private (EqMoment Moment, int? Slot)? _soundBefore;
    private string? _connectionAdvice;

    private void StartWelcome()
    {
        if (!_settings.FirstLaunch || _settings.WelcomeSeen) return;
        _welcome = new WelcomePage();
        Grid.SetRowSpan(_welcome, 3);
        Panel.SetZIndex(_welcome, 1);
        ((Grid)Content).Children.Add(_welcome);
        // Not only covered: the Tab key and screen readers must not find what is behind it either.
        Header.Visibility = Notices.Visibility = PageHeadset.Visibility = Visibility.Collapsed;
        _welcome.KeysCheck.IsChecked = _settings.VolumeBridge;
        _welcome.StartCheck.IsChecked = StartupCheck.IsChecked;
        _welcome.KeysCheck.Click += (_, _) => BridgeCheck.IsChecked = _welcome?.KeysCheck.IsChecked;
        _welcome.StartCheck.Click += (_, _) => StartupCheck.IsChecked = _welcome?.StartCheck.IsChecked; // goes back when Windows refuses: ShowStartupAsync
        _welcome.ScreenCheck.Click += (_, _) => SetScreenOff(_welcome?.ScreenCheck.IsChecked == true ? WelcomePage.AwayMinutes : 0);
        _welcome.Chosen += name => _ = PlayFromWelcomeAsync(name);
        _welcome.OutputBtn.Click += OnSoundSettings;
        _welcome.DoneBtn.Click += (_, _) => EndWelcome();
        ShowWelcomeState();
        ShowOutput();
    }

    internal WelcomePage? Welcome => _welcome;

    private void ShowWelcomeState()
    {
        if (_welcome == null) return;
        _welcome.OnlyShown(_shownModel != null);
        _welcome.ShowScreen(_dev is { ReadOnlyReason: null, HasScreen: true } && _hs.Station, _settings.ScreenOffMinutes);
        if (_shownModel is { } model && _model != null)
            _welcome.Show("\uE73E", "Good", $"{model.Name}: {ConnText.Text.ToLowerInvariant()}",
                "BaseDeck shows what this headset reports without changing anything on it, since write commands haven't been tested on real hardware yet. If you'd like to help test them, you can turn them on in Settings.", canPlay: false);
        else if (_dev == null || !_hs.Station)
            _welcome.Show("\uE9CE", "Warn", _connecting || _connectionAdvice == null ? "Looking for your headset…" : ConnText.Text,
                _connectionAdvice ?? "This takes a few seconds.", canPlay: false);
        else if (_dev.ReadOnlyReason is string why)
            _welcome.Show("\uE7BA", "Warn", "Connected (read-only)", $"BaseDeck is running in read-only mode because {why}", canPlay: false);
        else
            _welcome.Show("\uE73E", "Good", _headsetOn ? "Your headset is connected" : "Your base station is connected",
                (_headsetOn ? "" : "Turn the headset on to hear the difference. ") + "Your original settings are backed up automatically before any changes, so you can always restore them under Settings > Original settings.", canPlay: true);
    }

    /// <summary>Plays a preset, or puts back exactly what played before the first one: the curve and the choice.</summary>
    internal async Task PlayFromWelcomeAsync(string? name)
    {
        if (_dev is not { ReadOnlyReason: null } || !_hs.Station) return;
        if (name != null)
        {
            _soundBefore ??= (Moment, _soundSlot);
            if (_presets.FirstOrDefault(p => p.Name == name && p.Category == Presets.BuiltInPresets.Category) is { } p) Play(p);
            return;
        }
        if (_soundBefore is not { } before) return;
        _soundBefore = null;
        BeforeEqChange();
        GoTo(before.Moment);
        _eqDebounce.Stop();
        await ApplyEqAsync();
        if (before.Slot is int slot and not StationProtocol.CustomSlot && _soundBefore == null)
        {
            _soundChoice++;
            ShowSoundMode(slot);
            await RunDevice(d => d.SelectEqPresetAsync(slot));
        }
    }

    internal void EndWelcome()
    {
        if (_welcome == null) return;
        ((Grid)Content).Children.Remove(_welcome);
        _welcome = null;
        _soundBefore = null;
        Header.Visibility = Notices.Visibility = Visibility.Visible;
        foreach (var (tab, page) in Pages) page.Visibility = tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _settings.WelcomeSeen = true;
        _settings.Save();
        if (_shownModel != null) PageModel.FocusPrimary(TabHeadset);
        else PresetList.Focus();
    }
}

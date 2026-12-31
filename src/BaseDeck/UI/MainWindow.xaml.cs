using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Eq;
using BaseDeck.Presets;

namespace BaseDeck.UI;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly PresetLibrary _library = new();
    private List<EqPreset> _presets = new();
    private EqPreset? _current;

    private NovaProDevice? _dev;
    private bool _connecting;
    private bool _loading; // true while the UI is being filled from device state (suppresses writes)

    private readonly double[] _gains = new double[HardwareEq.BandCount];
    private readonly Slider[] _eqSliders = new Slider[HardwareEq.BandCount];
    private readonly TextBlock[] _eqValues = new TextBlock[HardwareEq.BandCount];

    private readonly DispatcherTimer _eqDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _saveTimer = new();
    private readonly DispatcherTimer _reconnect = new();
    private readonly DispatcherTimer _batteryPoll = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _volumePoll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _statusRevert = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _boundsSave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _pollingVolume;
    private string? _transientStatus;
    private CancellationTokenSource? _importCts;
    private bool _restoreMaximized;
    private int _micTargetPercent;

    private VolumeBridge? _bridge;
    private VolumeOsd? _osd;
    private TrayFlyout? _flyout;
    private int? _soundSlot;
    private System.Windows.Forms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _shutDown;
    private int _presetSelectionSeq;
    private HeadsetStatus _hs = new();
    private string? _lastHeadsetJson;

    private LatestWriter? _micWriter, _trWriter, _ledWriter, _offWriter, _gainWriter, _noiseWriter, _sidetoneWriter;
    private readonly MicLevel _micLevel;
    /// <summary>Combined mic level in percent (headset step × Windows level).</summary>
    private int? _micPercent;
    private readonly bool _startMinimized = AppEnv.StartMinimized;

    private readonly AppServices _services;

    internal MainWindow(AppServices services)
    {
        _services = services;
        PopUp = (title, text) => { if (!_exiting) (_osd ??= new VolumeOsd()).ShowMessage(title, text); };
        HotkeyTold = (title, text) => (_osd ??= new VolumeOsd()).ShowBrief(title, text);
        _micLevel = new MicLevel(services.Audio);
        _reconnect.Interval = services.ReconnectEvery;
        DropDowns.Start();
        InitializeComponent();
        _smallest = new(MinWidth, MinHeight);
        KeepWithin(services.Screen);
        ApplySavedBounds(_settings.Window);
        // Another monitor, or another scale on this one.
        LocationChanged += (_, _) => { FollowScreen(); ScheduleBoundsSave(); };
        DpiChanged += (_, _) => { FollowScreen(); LookAtTraySize(); };
        SizeChanged += (_, e) => { NoticeScroll.MaxHeight = e.NewSize.Height / 3; ScheduleBoundsSave(); };
        StateChanged += (_, _) => ScheduleBoundsSave();
        NoticeScroll.ScrollChanged += (_, _) => NoticeScroll.Margin = new(0, 0, 0, NoticeScroll.ScrollableHeight > 0 ? 10 : 0); // the last message brings its own gap, unless it is scrolled away
        Notices.FocusLost += FocusTab;
        PageGames.Now.FocusLost += FocusTab;
        BuildEqSliders();
        _eqDebounce.Tick += async (_, _) => { _eqDebounce.Stop(); await ApplyEqAsync(); };
        _saveTimer.Tick += async (_, _) => await SaveIfDueAsync();
        _reconnect.Tick += async (_, _) => { if (_model != null) await WatchPortsAsync(); else if (_dev == null) await ConnectAsync(); };
        _volumePoll.Tick += async (_, _) => await PollVolumeAsync(now: false);
        _batteryPoll.Tick += async (_, _) => await PollBatteryAsync();
        _statusRevert.Tick += (_, _) => RevertTransientStatus();
        _boundsSave.Tick += (_, _) => { _boundsSave.Stop(); SaveWindowBounds(); };
        _usbChangeDebounce.Tick += (_, _) => { _usbChangeDebounce.Stop(); HandleUsbChange(); };
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) => Shutdown();
        if (Application.Current != null) Application.Current.SessionEnding += OnSessionEnding;
        SetDeviceControlsEnabled();
        ShowBackup();
        if (_startMinimized) { ShowInTaskbar = false; WindowState = WindowState.Minimized; }
    }

    // ---------------------------------------------------------------------------------------
    // Startup / shutdown
    // ---------------------------------------------------------------------------------------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        this.ShowTitleBar();
        Theme.Changed += this.ShowTitleBar;
        Closed += (_, _) => Theme.Changed -= this.ShowTitleBar;
        RegisterNativeNotifications();
    }

    internal void ApplySavedBounds(AppSettings.WindowBounds? saved)
    {
        if (saved is not { Width: >= 200, Height: >= 200 }) return;
        if (!double.IsFinite(saved.Left) || !double.IsFinite(saved.Top) || !double.IsFinite(saved.Width) || !double.IsFinite(saved.Height)) return;
        var rect = new Rect(saved.Left, saved.Top, saved.Width, saved.Height);
        var dpi = VisualTreeHelper.GetDpi(this);
        if (!MonitorHelper.IntersectsWorkArea(rect, dpi)) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = Math.Max(MinWidth, saved.Width);
        Height = Math.Max(MinHeight, saved.Height);
        _restoreMaximized = saved.Maximized;
    }

    private void ScheduleBoundsSave()
    {
        if (!IsLoaded || _exiting || WindowState == WindowState.Minimized) return;
        _boundsSave.Stop();
        _boundsSave.Start();
    }

    internal AppSettings.WindowBounds? CaptureWindowBounds()
    {
        if (!IsLoaded || WindowState == WindowState.Minimized) return null;
        var rect = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (rect.Width < 200 || rect.Height < 200 || !double.IsFinite(rect.Left) || !double.IsFinite(rect.Top)) return null;
        if (!MonitorHelper.IntersectsWorkArea(rect, VisualTreeHelper.GetDpi(this))) return null;
        return new AppSettings.WindowBounds
        {
            Left = Math.Round(rect.Left),
            Top = Math.Round(rect.Top),
            Width = Math.Round(rect.Width),
            Height = Math.Round(rect.Height),
            Maximized = WindowState == WindowState.Maximized,
        };
    }

    private void SaveWindowBounds()
    {
        if (CaptureWindowBounds() is not { } b) return;
        var cur = _settings.Window;
        if (cur != null && cur.Left == b.Left && cur.Top == b.Top && cur.Width == b.Width && cur.Height == b.Height && cur.Maximized == b.Maximized) return;
        _settings.Window = b;
        _settings.Save();
    }

    /// <summary>
    /// Not larger than the screen: a 1366 x 768 laptop at 125 % has room for about 1090 x 570, and 1920 x 1080 at 200 % for less than
    /// the usual smallest size. Before the window is made, because Windows centres it with the size it has then.
    /// </summary>
    internal void KeepWithin(Size screen)
    {
        SetSmallest(screen);
        (Width, Height) = (Math.Min(Width, screen.Width - 16), Math.Min(Height, screen.Height - 16));
    }

    private readonly Size _smallest;

    /// <summary>The usual smallest size, or what there is room for on this screen.</summary>
    internal static Size SmallestOn(Size screen, Size usual) => new(Math.Clamp(screen.Width - 16, 0, usual.Width), Math.Clamp(screen.Height - 16, 0, usual.Height));

    private void SetSmallest(Size screen)
    {
        var s = SmallestOn(screen, _smallest);
        (MinWidth, MinHeight) = (s.Width, s.Height);
    }

    /// <summary>Only the smallest size changes: how large the window is stays up to the user.</summary>
    private void FollowScreen()
    {
        if (_services.ScreenOf(this) is { } screen) SetSmallest(screen);
    }

    private void WhileLoading(Action action)
    {
        bool was = _loading;
        _loading = true;
        try { action(); }
        finally { _loading = was; }
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        Icon = TrayIcon.WindowIcon;
        WhileLoading(() =>
        {
            BridgeCheck.IsChecked = _settings.VolumeBridge;
            PopupCheck.IsChecked = _settings.ShowVolumePopup;
            BatteryAlertCheck.IsChecked = _settings.LowBatteryAlert;
            TrayBatteryCheck.IsChecked = _settings.TrayBattery;
        });
        ShowStartup();
        ShowAbout();
        _settings.SaveFailed += why => Notices.Show("settings", NoticeKind.Error, $"Couldn't save settings: {why}", ("OK", () => Notices.Remove("settings")));

        if (_settings.Unreadable)
            Notices.Show("defaults", NoticeKind.Warning, "Couldn't read your settings file, so BaseDeck loaded the defaults. Your old file was kept as settings.json.unreadable in the data folder.",
                ("OK", () => Notices.Remove("defaults")));

        if (_services.ShowTray) CreateTray();
        if (_startMinimized) Hide();
        else if (_restoreMaximized) WindowState = WindowState.Maximized;
        UpdateExitButton();

        ReloadPresets();
        StartBridge();
        WatchSystem();
        _reconnect.Start();
        _volumePoll.Start();
        _batteryPoll.Start();
        StartPages();
        StartModels();
        StartWelcome();
        await ConnectAsync();
        if (_exiting) return;
        if (Environment.GetCommandLineArgs().Contains("--tray-popup")) { await Task.Delay(1500); if (!_exiting) ShowFlyout(); }
    }

    private void OnBatteryAlertToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.LowBatteryAlert = BatteryAlertCheck.IsChecked == true;
        _settings.Save();
        UpdateExitButton();
    }

    private void OnExitApp(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app) app.Quit();
        else ForceClose();
    }

    internal void UpdateExitButton()
    {
        if (ExitAppBtn == null || TrayCloseNote == null) return;
        ExitAppBtn.Content = _settings.Voice.On ? "Exit BaseDeck (stops mic routing)" : "Exit BaseDeck";
        TrayCloseNote.Visibility = NeededInTray ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartBridge()
    {
        if (_bridge != null) return;
        try
        {
            _bridge = new VolumeBridge(raw => _dev is { } d ? d.SetStationVolumeAsync(raw) : throw new InvalidOperationException("No base station."),
                _services.Audio, _services.VolumeInput?.Invoke(), AppEnv.PipeName, a => Dispatcher.BeginInvoke(a));
            _bridge.ShowLevel += p => { if (!_exiting && _settings.ShowVolumePopup) (_osd ??= new VolumeOsd()).ShowLevel(p, _bridge?.IsMuted ?? false); };
            _bridge.LevelChanged += ShowVolume;
            _bridge.StateChanged += () => { ShowBridgeStatus(); ShowMuted(); RefreshFlyout(); ShowTrayText(); };
            _bridge.HeadsetCommand += OnHeadsetCommandAsync;
            _bridge.SetEnabled(_settings.VolumeBridge);
            _lastHeadsetJson = null;
            PublishHeadset();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            StopBridge();
            BridgeStatus.Text = "Unavailable: Windows Audio didn't respond. Restart BaseDeck to try again.";
        }
    }

    private void StopBridge()
    {
        _bridge?.Dispose();
        _bridge = null;
    }

    /// <summary>Say whether Windows' volume controls reach the headset right now, and if not, why.</summary>
    private void ShowBridgeStatus()
    {
        ShowOutput();
        if (_bridge == null) return;
        BridgeStatus.Text = (_bridge.Mode, _bridge.IsDefault, _bridge.Known) switch
        {
            _ when !_settings.VolumeBridge => "Off. Only the headset dial and BaseDeck's slider change the volume.",
            _ when _dev == null => "Waiting for the base station.",
            (BridgeMode.Native, _, _) => "Windows already controls this headset's volume natively.",
            (BridgeMode.Inactive, _, _) => "Windows doesn't list the headset as an audio output. Make sure it's enabled in Settings > System > Sound.",
            (_, false, _) => "Paused while Windows outputs to another device. Switch Windows output to the headset to control its volume here.",
            (_, _, false) => "Waiting for the headset's volume.",
            _ => "On. Volume keys, Windows sliders, and scrolling over the taskbar speaker icon control the headset volume. The Windows slider snaps back to 100%, and the pop-up shows the real level. " +
                "While an administrator window has focus, Windows blocks volume keys from reaching BaseDeck, so use the headset dial instead.",
        };
    }

    /// <summary>
    /// Windows plays through another device: said where the volume is and on the first launch, or BaseDeck seems broken.
    /// While the headset is off nobody is listening to it, so the page stays quiet.
    /// </summary>
    private void ShowOutput()
    {
        bool elsewhere = _dev != null && _hs.Station && _bridge is { HasOutput: true, IsDefault: false };
        string Advice(string sound) => $"Windows is playing through another device. Choose the headset as the output to hear {sound}{(_settings.VolumeBridge ? " and use the volume keys" : "")}.";
        OutputNote.Visibility = elsewhere && _headsetOn ? Visibility.Visible : Visibility.Collapsed;
        OutputText.Text = Advice("your EQ");
        _welcome?.ShowOutput(elsewhere ? Advice("the difference") : null);
    }

    private void OnSoundSettings(object sender, RoutedEventArgs e) => OpenSoundSettings();

    /// <summary>Said once, when closing the window leaves BaseDeck in the tray. Windows cuts it off after 255 characters.</summary>
    internal const string TrayHint = "Click the tray icon for quick controls, double-click to open the window, or right-click to exit. If it's hidden, click the ^ arrow on the taskbar.";

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_exiting && _tray != null && NeededInTray)
        {
            // Keep volume control, the mix, screen care, game profiles, the voice and battery messages alive in the tray, also while the headset happens to be unplugged.
            e.Cancel = true;
            Hide();
            if (!_settings.TrayHintShown)
            {
                _tray?.ShowBalloonTip(4000, "BaseDeck is still running", TrayHint,
                    System.Windows.Forms.ToolTipIcon.None);
                _settings.TrayHintShown = true;
                _settings.Save();
            }
            return;
        }
        Shutdown();
    }

    /// <summary>Close for real, whatever would normally keep the app in the tray.</summary>
    internal void ForceClose() { _exiting = true; Close(); }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e) => EndSession(e.ReasonSessionEnding == ReasonSessionEnding.Shutdown);

    internal void EndSession(bool pcGoesOff)
    {
        _exiting = true;
        Shutdown(pcGoesOff);
    }

    private void Shutdown(bool pcGoesOff = false)
    {
        if (_shutDown) return;
        _shutDown = true;
        _exiting = true;
        _boundsSave.Stop();
        SaveWindowBounds();
        _statusRevert.Stop();
        _trayClickTimer?.Stop();
        _traySizeLater.Stop();
        _importCts?.Cancel();
        if (Application.Current != null) Application.Current.SessionEnding -= OnSessionEnding;
        UnwatchSystem();
        StopPages();
        _reconnect.Stop();
        _volumePoll.Stop();
        _batteryPoll.Stop();
        var dev = _dev;
        _dev = null;
        _saveTimer.Stop();
        if (dev != null)
        {
            RunTeardownSync(dev, pcGoesOff && _startsAtSignIn);
        }
        StopSoundPages(); // after the headset: Windows' sound can keep these waiting, and at shutdown there may be no time left
        LeaveModel();
        _eqDebounce.Stop();
        StopBridge();
        dev?.Dispose();
        _micLevel.Dispose();
        _services.Audio.Dispose();
        if (_tray != null)
        {
            Theme.Changed -= UpdateTrayMenuTheme;
            var menu = _tray.ContextMenuStrip;
            _tray.Visible = false;
            _trayIcon?.Dispose();
            _trayIcon = null;
            _tray.ContextMenuStrip = null;
            _tray.Dispose();
            menu?.Dispose();
            _tray = null;
        }
        _trayBoldFont?.Dispose();
        _trayBoldFont = null;
        if (_osd != null) { _osd.Close(); _osd = null; }
        if (_flyout != null) { _flyout.ForceClose(); _flyout = null; }
    }


    private void ShowFlyout()
    {
        if (_exiting) return;
        if (_flyout == null)
        {
            _flyout = new TrayFlyout();
            _flyout.Closed += (_, _) => _flyout = null;
            _flyout.VolumeRequested += p => _bridge?.SetPercent(p);
            _flyout.MuteToggled += () => { _bridge?.ToggleMute(); RefreshFlyout(); };
            // Everything else goes through the main window's own controls, so both stay in step.
            _flyout.MicRequested += v => MicSlider.Value = v;
            _flyout.MicMuteToggled += ToggleMicMute;
            _flyout.MixRequested += MoveMix;
            _flyout.NoiseRequested += m => NoiseButton(m).IsChecked = true;
            _flyout.TransparencyRequested += v => TrSlider.Value = v;
            _flyout.SidetoneRequested += v => { if (v is >= 0 and <= 3) SidetoneButtons[v].IsChecked = true; };
            _flyout.PresetRequested += PlayFavourite;
            _flyout.OpenRequested += ShowFromTray;
        }
        RefreshFlyout(force: true);
        _flyout.ShowNearTray();
    }

    /// <summary>Push current state to the tray pop-up (only while it's open, unless forced).</summary>
    private void RefreshFlyout(bool force = false)
    {
        if (_exiting || _flyout == null || (!force && !_flyout.IsVisible)) return;
        if (_shownModel is { } model) { _flyout.Update(ModelFlyout(model)); return; }
        bool custom = _soundSlot == 4;
        string eqName = _soundSlot switch
        {
            0 => "Flat", 1 => "Bass Boost", 2 => "Focus", 3 => "Smiley",
            4 => _current?.Name ?? PresetTitle.Text,
            null => "",
            _ => "Base station preset",
        };
        _flyout.Update(new FlyoutState
        {
            Station = _dev != null && _hs.Station,
            BlindTest = _blindTest,
            ReadOnly = _dev?.ReadOnlyReason != null,
            HeadsetOn = _hs.HeadsetOn == true,
            Battery = _hs.Battery,
            Charging = _hs.Charging == true,
            Spare = _hs.SpareKnown ? _hs.Spare : null,
            Volume = _bridge?.Percent ?? 0,
            Muted = _bridge?.IsMuted ?? false,
            VolumeAvailable = _bridge != null,
            MicVolume = _micPercent,
            MicMuted = MicIsMuted, MicMutedHere = _micMuted,
            Mix = _settings.MixUsed ? _mix : null,
            Noise = _hs.Noise,
            Transparency = _hs.Transparency,
            Sidetone = _hs.Sidetone,
            Favorites = _presets.Where(p => p.IsFavorite).Select(p => (p.Key, p.Name)).ToList(),
            ActiveKey = custom ? (_current ?? _presets.FirstOrDefault(p => p.Name == PresetTitle.Text))?.Key : null,
            EqName = eqName.Length > 0 ? "Playing: " + eqName + (_games.Playing is { } g ? $" ({ShortName(g)})" : "") : "",
        });
    }

    private void OnMute(object sender, RoutedEventArgs e) => _bridge?.ToggleMute();

    private bool _micMuted; // in Windows
    private bool MutedOnHeadset => _headsetOn && _hs.MicMuted == true;
    private bool MicIsMuted => _micMuted || MutedOnHeadset;

    /// <summary>No command is known that presses the headset's own mute button, so this mutes its microphone in Windows.</summary>
    private void OnMicMute(object sender, RoutedEventArgs e) => ToggleMicMute();

    internal void ToggleMicMute()
    {
        if (MutedOnHeadset && !_micMuted) return;
        _micLevel.SetMuted(!_micMuted);
        ShowMicMuted();
        PageMic.ShowHeadset(WhyVoiceSilent);
    }

    private void ShowMicMuted()
    {
        _micMuted = _micLevel.Muted == true;
        bool stuck = MutedOnHeadset && !_micMuted; // only the headset's button ends that
        MicMuteIcon.Text = MicIsMuted ? "\uEC54" : "\uE720";
        MicMuteIcon.Use(TextBlock.ForegroundProperty, MicIsMuted ? "Warn" : "Fg");
        MicMuteBtn.IsEnabled = !stuck && (_micMuted || MicSlider.IsEnabled);
        MicMuteBtn.ToolTip = stuck ? "Muted on the headset. Press the headset's mute button to unmute." : (_micMuted ? "Unmute" : "Mute") + "\nMutes in Windows only. The headset mute LED only responds to the physical button.";
        System.Windows.Automation.AutomationProperties.SetName(MicMuteBtn, MicIsMuted ? "Unmute microphone" : "Mute microphone");
        MicMutedText.Text = MutedOnHeadset ? " · muted on the headset" : _micMuted ? " · muted" : "";
        UpdateSliderLabels();
        RefreshFlyout();
        ShowTrayText();
    }

    private void ShowMuted()
    {
        bool muted = _bridge?.IsMuted == true;
        MuteIcon.Text = muted ? "\uE74F" : "\uE767";
        MuteIcon.Use(TextBlock.ForegroundProperty, muted ? "Warn" : "Fg");
        MuteBtn.ToolTip = muted ? "Unmute" : "Mute";
        System.Windows.Automation.AutomationProperties.SetName(MuteBtn, muted ? "Unmute sound" : "Mute sound");
        VolValue.Text = muted ? "Muted" : $"{VolSlider.Value:0}%";
    }

    private void ShowVolume(int percent)
    {
        WhileLoading(() =>
        {
            VolSlider.Value = percent;
            ShowMuted();
        });
        RefreshFlyout();
        ShowTrayText();
    }

    private void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        VolValue.Text = $"{e.NewValue:0}%";
        if (_loading || !IsLoaded) return;
        _bridge?.SetPercent((int)Math.Round(e.NewValue));
    }

    internal void ShowFromTray()
    {
        if (_exiting) return;
        ShowStartup(); // may have been changed in Task Manager meanwhile
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // ---------------------------------------------------------------------------------------
    // Presets
    // ---------------------------------------------------------------------------------------

    internal void ReloadPresets()
    {
        _presets = _library.LoadAll();
        var favs = (_settings.Favorites ??= new()).ToHashSet();
        foreach (var p in _presets) p.IsFavorite = favs.Contains(p.Key);
        if (_current != null) _current = Again(_current) ?? _current;
        ApplyFilter();
        if (_library.Unreadable.Count == 0) Notices.Remove("presets");
        else Notices.Show("presets", NoticeKind.Warning, $"Some preset files couldn't be read and aren't listed: {string.Join(", ", _library.Unreadable)}. The files weren't modified.",
            ("OK", () => Notices.Remove("presets")));
        PresetsForGames();
    }

    /// <summary>The same preset after the list was read anew. The user's own are the same as long as the file is, whatever they are called.</summary>
    private EqPreset? Again(EqPreset p) => _presets.Contains(p) ? p
        : (p.FilePath == null ? null : _presets.FirstOrDefault(x => x.FilePath == p.FilePath)) ?? _presets.FirstOrDefault(x => x.Key == p.Key);

    private void ApplyFilter()
    {
        string q = Search.Text.Trim();
        SearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        string cat = CategoryFilter();
        var items = _presets.Where(p =>
            (cat == "All" || p.Category == cat || (cat == "Favorites" && p.IsFavorite)) &&
            (q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)).ToList();
        var sel = PresetList.SelectedItem is EqPreset old ? Again(old) : null;
        WhileLoading(() =>
        {
            PresetList.ItemsSource = items;
            if (sel != null && items.Contains(sel)) PresetList.SelectedItem = sel;
        });
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = q.Length > 0 ? cat == "All" ? $"No preset matches \"{q}\"." : $"Nothing in {cat} matches \"{q}\"." : cat switch
        {
            "Favorites" => "Click the star next to a preset to keep it here and in the tray pop-up.",
            "My presets" => "Adjust the sliders and click \"Save…\", or import a shared preset.",
            _ => "",
        };
    }

    internal void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is EqPreset p) FavoriteChanged(p);
    }

    private void FavoriteChanged(EqPreset p)
    {
        // Only this one: favourites that aren't listed right now keep their place.
        _settings.Favorites.RemoveAll(k => k == p.Key);
        if (p.IsFavorite) _settings.Favorites.Add(p.Key);
        _settings.Save();
        if (CatFav.IsChecked == true) ApplyFilter();
        PresetsForGames();
        RefreshFlyout();
    }

    private string CategoryFilter()
    {
        foreach (var rb in FindChips())
            if (rb.IsChecked == true) return (string)rb.Content;
        return "All";
    }

    private IEnumerable<RadioButton> FindChips() =>
        (CatAll.Parent as Panel)?.Children.OfType<RadioButton>() ?? Enumerable.Empty<RadioButton>();

    private void OnSearch(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void OnCategory(object sender, RoutedEventArgs e) { if (IsLoaded) ApplyFilter(); }

    private async void OnPresetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && PresetList.SelectedItem is EqPreset p) await PlayAsync(p);
    }

    /// <summary>Clicking the selected preset, or Enter on it, plays it again: after edits, or after a built-in sound mode.</summary>
    private async void OnPresetClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: EqPreset p } || p != _selectedAtPress) return;
        for (var o = e.OriginalSource as DependencyObject; o != null && o != sender; o = VisualTreeHelper.GetParent(o))
            if (o is ToggleButton) return; // the star
        await PlayAsync(p);
    }

    private object? _selectedAtPress;
    private void OnPresetPress(object sender, System.Windows.Input.MouseButtonEventArgs e) => _selectedAtPress = PresetList.SelectedItem;

    internal void OnPresetKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // The one with the keyboard on it: after renaming or deleting that isn't always the one that plays.
        var p = (e.OriginalSource as ListBoxItem)?.DataContext as EqPreset ?? PresetList.SelectedItem as EqPreset;
        if (p == null || e.OriginalSource is ToggleButton) return;
        if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Play(p); }
        else if (e.Key == System.Windows.Input.Key.Delete && p.Source == PresetSource.Mine) { e.Handled = true; AskToDelete(p); }
        else if (e.Key == System.Windows.Input.Key.F2 && p.Source == PresetSource.Mine) { e.Handled = true; AskNewName(p); }
    }

    /// <summary>A right-click opens the menu. It would also select the preset, and that plays it.</summary>
    private void OnPresetRightPress(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;

    private void OnPresetMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: EqPreset p, ContextMenu: { } menu }) FillPresetMenu(menu, p);
    }

    internal void FillPresetMenu(ContextMenu menu, EqPreset p)
    {
        menu.Items.Clear();
        System.Windows.Automation.AutomationProperties.SetName(menu, p.Name);
        void Add(string text, Action click, string? key = null, bool on = false)
        {
            var i = new MenuItem { Header = text, InputGestureText = key ?? "", IsChecked = on };
            i.Click += (_, _) => click();
            menu.Items.Add(i);
        }
        bool mine = p.Source == PresetSource.Mine;
        if (mine) Add("_Rename…", () => AskNewName(p), "F2");
        Add("_Share", () => Share(p.Name, p.HardwareGains));
        Add("_Favorite", () => { p.IsFavorite = !p.IsFavorite; FavoriteChanged(p); }, on: p.IsFavorite);
        if (mine) Add("_Delete…", () => AskToDelete(p), "Del");
    }

    private void AskNewName(EqPreset p)
    {
        bool keyboard = PresetList.IsKeyboardFocusWithin;
        var name = Prompt.Ask(this, "Rename preset", $"New name for \"{p.Name}\":", p.Name, "Rename",
            n => _presets.Any(x => x.Source == PresetSource.Mine && x.FilePath != p.FilePath && string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase)) ? "You already have a preset with this name." : null);
        if (name != null && name != p.Name && RenameMine(p, name) is { } renamed) ShowInList(renamed, keyboard);
    }

    /// <summary>Another name for the same file. Whatever refers to the preset by its name follows; the EQ that plays is left alone.</summary>
    internal EqPreset? RenameMine(EqPreset p, string name)
    {
        EqPreset renamed;
        try { renamed = PresetLibrary.Rename(p, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            App.Log(ex);
            Notices.Show("preset", NoticeKind.Error, $"\"{p.Name}\" couldn't be renamed: {ex.Message}", ("OK", () => Notices.Remove("preset")));
            return null;
        }
        Notices.Remove("preset");
        string NewTitle(string title) => title.StartsWith(p.Name, StringComparison.Ordinal) ? name + title[p.Name.Length..] : title; // "Bass (edited)"
        _settings.Favorites.RemoveAll(k => k == renamed.Key); // left over from one that was deleted
        int star = _settings.Favorites.IndexOf(p.Key);
        if (star >= 0) _settings.Favorites[star] = renamed.Key;
        if (_settings.LastPresetKey == p.Key || (_settings.LastPresetKey == null && _settings.LastPreset == p.Name)) (_settings.LastPreset, _settings.LastPresetKey) = (name, renamed.Key);
        foreach (var g in _settings.Games.Where(g => g.Preset == p.Key)) g.Use(renamed);
        if (_eqPlaying == p.Key) _eqPlaying = renamed.Key;
        if (_session?.Eq is { } own && own.Preset == p.Key) { (own.Preset, own.Title) = (renamed.Key, NewTitle(own.Title)); _session.Save(); }
        _settings.Save();
        bool current = _current?.FilePath == p.FilePath;
        ReloadPresets();
        if (current && _current is { } now) ShowPresetHeader(now, NewTitle(PresetTitle.Text));
        RefreshFlyout();
        return _presets.FirstOrDefault(x => x.FilePath == p.FilePath);
    }

    /// <summary>Bring a preset into view, without playing it.</summary>
    private void ShowInList(EqPreset p, bool focus)
    {
        if (!PresetList.Items.Contains(p)) Search.Text = ""; // it was found by its old name
        PresetList.ScrollIntoView(p);
        PresetList.UpdateLayout();
        if (focus) (PresetList.ItemContainerGenerator.ContainerFromItem(p) as ListBoxItem)?.Focus();
    }

    /// <summary>Play a preset with its own curve, whatever is selected or edited now.</summary>
    private void Play(EqPreset asked)
    {
        if (_blindTest) return; // chosen in the tray: it would be shown and remembered, but not heard
        if (Again(asked) is not { } p) return;
        if (!(PresetList.ItemsSource as IEnumerable<EqPreset> ?? []).Contains(p)) { CatAll.IsChecked = true; Search.Text = ""; ApplyFilter(); }
        if (PresetList.SelectedItem == p) _ = PlayAsync(p); // with its own curve, after edits
        else PresetList.SelectedItem = p;
        PresetList.ScrollIntoView(p);
    }

    /// <summary>From the tray pop-up.</summary>
    internal void PlayFavourite(string key)
    {
        if (_presets.FirstOrDefault(x => x.Key == key) is { } p) Play(p);
    }

    private async Task PlayAsync(EqPreset p)
    {
        BeforeEqChange();
        int seq = ++_presetSelectionSeq;
        _current = p;
        ShowPresetHeader(p, p.Name);
        if (_settings.LastPresetKey != p.Key && !GameHasEq)
        {
            _settings.LastPreset = p.Name;
            _settings.LastPresetKey = p.Key;
            _settings.Save();
        }
        var gains = await Task.Run(() => p.HardwareGains);
        if (_exiting || seq != _presetSelectionSeq || _current != p) return;
        SetGains(gains, p.Parametric);
        ShowPresetHeader(p, p.Name);
        ScheduleEqApply();
    }

    private void ShowPresetHeader(EqPreset? p, string title)
    {
        PresetTitle.Text = title;
        Legend.Visibility = p?.Parametric != null ? Visibility.Visible : Visibility.Collapsed;
        DeleteBtn.Visibility = p?.Source == PresetSource.Mine ? Visibility.Visible : Visibility.Collapsed;
        if (p?.Parametric != null)
        {
            double err = HardwareEq.RmsError(p.HardwareGains, p.Parametric);
            FitText.Text = $"Imported curve fitted to the base station's 10 bands · estimated match ±{err:0.0} dB"
                         + (err > 1.5 ? " (narrow peaks can't be matched exactly)" : "");
        }
        else FitText.Text = p?.Description ?? (p != null ? "Custom preset." : "Saved on the base station, so it applies to every app and source without virtual audio devices.");
    }


    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var ask = new ImportDialog(_services.Paste(), OpenLink) { Owner = this };
        if (ask.ShowDialog() == true && ask.Result is { } found) await ImportAsync(found, ask.PresetName);
    }

    private void OnShare(object sender, RoutedEventArgs e) => Share(PresetTitle.Text == EqOnStation ? "My EQ" : PresetTitle.Text, _gains);

    private void Share(string name, IReadOnlyList<double> gains) => ShowResult(_services.Copy(ShareText.Write(name, gains))
        ? $"Copied \"{name}\". Paste it anywhere to share, or load it in BaseDeck via \"Import…\"."
        : "The clipboard is busy. Try again.");

    private string BaseApplyStatus => _dev == null ? "Not connected. You can preview presets and sliders, but nothing is sent to the headset."
        : _dev is { ReadOnlyReason: null } && _hs.Station ? "" : "Read-only";

    /// <summary>What came of something the user asked for, also for a screen reader. "Applied" comes with every step of a slider and isn't said.</summary>
    private void ShowResult(string text, bool revert = true)
    {
        ApplyStatus.Text = text;
        ApplyStatus.SayAgain();
        ScheduleStatusRevert(text, revert ? 4000 : 0);
    }

    private void ScheduleStatusRevert(string text, int delayMs)
    {
        _statusRevert.Stop();
        if (delayMs <= 0) { _transientStatus = null; return; }
        _transientStatus = text;
        _statusRevert.Interval = TimeSpan.FromMilliseconds(delayMs);
        _statusRevert.Start();
    }

    private void RevertTransientStatus()
    {
        _statusRevert.Stop();
        if (_transientStatus != null && ApplyStatus.Text == _transientStatus)
            ApplyStatus.Text = BaseApplyStatus;
        _transientStatus = null;
    }

    private void OnCancelImport(object sender, RoutedEventArgs e) => _importCts?.Cancel();

    internal async Task ImportAsync(PastedPreset found, string? name = null)
    {
        const string getting = "Downloading preset…";
        string before = ApplyStatus.Text;
        ImportBtn.IsEnabled = false;
        Notices.Remove("import"); // or the same error after "Try again" looks as if nothing had happened
        using var cts = new CancellationTokenSource();
        _importCts = cts;
        if (found.Link != null)
        {
            CancelImportBtn.Visibility = Visibility.Visible;
            ShowResult(getting, revert: false);
        }
        try
        {
            var p = await PresetLibrary.ImportAsync(found, name, _services.Web?.Invoke(), cts.Token);
            if (_exiting) return;
            ReloadPresets();
            Play(p);
            ShowResult($"Imported \"{p.Name}\"");
            var skipped = p.SkippedFilters.Concat(found.Skipped).Distinct().ToList();
            if (skipped.Count > 0)
                Notices.Show("import", NoticeKind.Warning, $"\"{p.Name}\" uses unsupported filter types ({string.Join(", ", skipped)}), so it won't sound identical to the original.",
                    ("OK", () => Notices.Remove("import")));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (!_exiting) ShowResult("Import canceled.");
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            if (!_exiting) Notices.Show("import", NoticeKind.Error, "Couldn't import preset. " + ex.Message, ("Try again", () => _ = ImportAsync(found, name)), ("Close", () => Notices.Remove("import")));
        }
        finally
        {
            if (_importCts == cts) _importCts = null;
            CancelImportBtn.Visibility = Visibility.Collapsed;
            ImportBtn.IsEnabled = true;
            if (ApplyStatus.Text == getting) ApplyStatus.Text = before == getting ? BaseApplyStatus : before;
        }
    }

    private void OnSaveMine(object sender, RoutedEventArgs e)
    {
        // Saving keeps ten band levels. An imported curve is more than that, so suggest a new name next to it.
        var gains = (double[])_gains.Clone(); // the tray and the headset stay live while a question is open
        var mine = _current?.Source == PresetSource.Mine ? _current : null;
        var name = Prompt.Ask(this, "Save preset", "Name for this EQ:",
            mine is { Parametric: null } ? mine.Name : mine != null ? mine.Name + " (edited)" : _current != null && PresetTitle.Text != _current.Name ? PresetTitle.Text : "", "Save");
        if (name == null) return;
        bool updatingCurrent = mine is { Parametric: null } && string.Equals(mine.Name, name, StringComparison.OrdinalIgnoreCase);
        if (!updatingCurrent && _presets.Any(p => p.Source == PresetSource.Mine && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            if (!Prompt.Confirm(this, "Save preset", $"You already have a preset named \"{name}\". Replace it?", "Replace")) return;
        }
        try
        {
            var saved = PresetLibrary.SaveMine(name, gains);
            ReloadPresets();
            Play(saved);
            Notices.Remove("preset");
            ShowResult($"Saved as \"{saved.Name}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            Notices.Show("preset", NoticeKind.Error, $"\"{name}\" couldn't be saved: {ex.Message}", ("OK", () => Notices.Remove("preset")));
        }
    }

    private void OnDeleteMine(object sender, RoutedEventArgs e)
    {
        if (_current is { Source: PresetSource.Mine } p) AskToDelete(p);
    }

    private void AskToDelete(EqPreset p)
    {
        bool keyboard = PresetList.IsKeyboardFocusWithin;
        int at = PresetList.Items.IndexOf(p);
        // Another preset can be chosen in the tray while the question is open: keep to the one that was asked about.
        if (!Prompt.Confirm(this, "Delete preset", $"Delete \"{p.Name}\"? This can't be undone.", "Delete")) return;
        DeleteMine(p);
        if (keyboard && PresetList.Items.Count > 0) ShowInList((EqPreset)PresetList.Items[Math.Clamp(at, 0, PresetList.Items.Count - 1)], focus: true);
    }

    internal void DeleteMine(EqPreset p)
    {
        if (p is not { Source: PresetSource.Mine, FilePath: { } path }) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            Notices.Show("preset", NoticeKind.Error, $"\"{p.Name}\" couldn't be deleted: {ex.Message}", ("OK", () => Notices.Remove("preset")));
            return;
        }
        if (_current?.FilePath == path)
        {
            // The curve keeps playing until something else is chosen.
            ShowPresetHeader(null, $"{p.Name} (deleted)");
            _current = null;
            _presetSelectionSeq++;
        }
        ReloadPresets();
    }

    // ---------------------------------------------------------------------------------------
    // EQ
    // ---------------------------------------------------------------------------------------

    private void BuildEqSliders()
    {
        for (int i = 0; i < HardwareEq.BandCount; i++)
        {
            var value = new TextBlock { Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Center, Text = "0" };
            var slider = new Slider { Style = (Style)FindResource("EqSlider"), HorizontalAlignment = HorizontalAlignment.Center, Tag = i };
            string band = HardwareEq.Labels[i];
            System.Windows.Automation.AutomationProperties.SetName(slider, band.EndsWith('k') ? $"{band[..^1]} kilohertz" : $"{band} hertz");
            slider.ToolTip = "Double-click to reset to 0 dB";
            slider.ValueChanged += OnEqSlider;
            slider.MouseDoubleClick += (s, _) => ((Slider)s).Value = 0;
            slider.KeepFinger();
            var label = new TextBlock { Text = HardwareEq.Labels[i], Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Center };
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(slider, 1); Grid.SetRow(label, 2);
            slider.Margin = new Thickness(0, 4, 0, 4);
            g.Children.Add(value); g.Children.Add(slider); g.Children.Add(label);
            SliderHost.Children.Add(g);
            _eqSliders[i] = slider;
            _eqValues[i] = value;
        }
        Graph.Set(null, _gains);
    }

    private void SetGains(IReadOnlyList<double> gains, IReadOnlyList<ParametricBand>? target)
    {
        WhileLoading(() =>
        {
            for (int i = 0; i < HardwareEq.BandCount; i++)
            {
                _gains[i] = HardwareEq.Quantize(gains[i]);
                _eqSliders[i].Value = _gains[i];
                _eqValues[i].Text = FormatDb(_gains[i]);
            }
        });
        Graph.Set(target, _gains);
    }

    // For the tests: what is on screen, and moving a slider.
    internal double EqValue(int band) => _gains[band];
    internal void SetBand(int band, double db) => _eqSliders[band].Value = db;

    private static string FormatDb(double v) => v == 0 ? "0" : v.ToString("+0.#;-0.#");

    private void OnEqSlider(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var s = (Slider)sender;
        int i = (int)s.Tag;
        if (!_loading) BeforeEqChange(i);
        _gains[i] = HardwareEq.Quantize(s.Value);
        _eqValues[i].Text = FormatDb(_gains[i]);
        if (_loading) return;
        _presetSelectionSeq++;
        Graph.Set(_current?.Parametric, _gains);
        if (_current != null && !PresetTitle.Text.EndsWith(" (edited)"))
            PresetTitle.Text += " (edited)";
        ScheduleEqApply();
    }

    private void OnFlat(object sender, RoutedEventArgs e)
    {
        BeforeEqChange();
        _current = null;
        _presetSelectionSeq++;
        PresetList.SelectedItem = null;
        ShowPresetHeader(null, "Flat");
        SetGains(new double[HardwareEq.BandCount], null);
        ScheduleEqApply();
    }

    // Throttle (not debounce): changes are heard while a slider is still being dragged.
    private void ScheduleEqApply() { if (!_exiting && !_blindTest && !_eqDebounce.IsEnabled) _eqDebounce.Start(); }

    private bool _applyingEq, _eqChangedMeanwhile;

    /// <returns>False if it didn't go out.</returns>
    private async Task<bool> ApplyEqAsync()
    {
        if (_exiting || _dev is not { } dev || !_hs.Station) return false; // a station that is still starting shows its own curve in a moment
        if (_applyingEq) { _eqChangedMeanwhile = true; return true; } // one at a time, and always finish with the newest
        _applyingEq = true;
        try
        {
            do
            {
                _eqChangedMeanwhile = false;
                int choice = _soundChoice;
                var g = (double[])_gains.Clone();
                _backup?.BeforeEqWrite(dev.ProductId);
                SendingInGame();
                if (!await RunDevice(d => d.SetCustomEqAsync(g), save: !GameHasEq) || _exiting || _dev == null) return false; // also selects the Custom slot
                ForgetBlindTest();
                if (choice != _soundChoice && !_eqChangedMeanwhile) return true; // a built-in sound mode was chosen meanwhile, and is sent after this
            } while (_eqChangedMeanwhile);
            string applied = _headsetOn ? "Applied" : GameHasEq ? "Sent to the base station; active once the headset turns on" : "Saved to the base station; active once the headset turns on";
            ApplyStatus.Text = applied;
            ScheduleStatusRevert(applied, _headsetOn ? 3000 : 0);
            ShowSoundMode(StationProtocol.CustomSlot);
            return true;
        }
        finally { _applyingEq = false; }
    }
    private int _soundChoice;

    // Base-station sound mode: the built-in curves (slots 0–3) or the Custom slot (4) that the EQ writes to.
    // The base station plays exactly one of them; the built-in shapes can't be read back.
    private RadioButton[] SoundModeButtons => new[] { SmFlat, SmBass, SmFocus, SmSmiley, SmCustom };

    private void ShowSoundMode(int? slot)
    {
        WhileLoading(() =>
        {
            foreach (var b in SoundModeButtons) b.IsChecked = false;
            if (slot is >= 0 and <= 4) SoundModeButtons[slot.Value].IsChecked = true;
        });

        _soundSlot = slot;
        if (slot != 0) _comparing = false;
        KeepComparing();
        ShowHistory();
        RefreshFlyout();
        bool custom = slot == 4;
        Graph.Opacity = SliderHost.Opacity = custom ? 1 : 0.4;
        SoundModeNote.Text = slot switch
        {
            0 when _comparing => "Comparing without EQ.",
            0 => "Playing without EQ.",
            4 or null => "",
            _ => "Using a built-in base station sound mode. Its curve can't be displayed.",
        };
        SoundModeNote.Visibility = SoundModeNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EqChangedInGame();
    }

    private async void OnSoundMode(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        int slot = Array.IndexOf(SoundModeButtons, (RadioButton)sender);
        _comparing = false;
        if (slot != StationProtocol.CustomSlot)
        {
            // The last choice wins: don't let a curve that was about to be sent switch back to Custom.
            _eqDebounce.Stop();
            _eqChangedMeanwhile = false;
            _soundChoice++;
        }
        ShowSoundMode(slot);
        if (BeforeBlindTest is { } before && !EditingEq)
        {
            // The Custom slot still holds what was compared: the user's own curve goes back in along with this.
            before.Slot = slot;
            _settings.Save();
            _blindTries = 0;
            await EndBlindTestAsync();
            if (!GameHasEq) ScheduleSave();
        }
        else if (slot == 4 && _eqShown) await ApplyEqAsync(); // re-send the custom curve so the slot holds what's on screen
        else await RunDevice(d => d.SelectEqPresetAsync(slot), save: !GameHasEq);
    }

    // ---------------------------------------------------------------------------------------
    // Headset settings
    // ---------------------------------------------------------------------------------------

    private RadioButton[] SidetoneButtons => new[] { St0, St1, St2, St3 };
    private RadioButton NoiseButton(NoiseMode m) => m switch { NoiseMode.Anc => NcAnc, NoiseMode.Transparency => NcTr, _ => NcOff };

    private static readonly string[] AutoOffNames = { "Never", "1 min", "5 min", "10 min", "15 min", "30 min", "60 min" };

    private void UpdateSliderLabels()
    {
        TrValue.Text = $"{TrSlider.Value:0}";
        MicValue.Text = MicIsMuted ? "Muted" : $"{MicSlider.Value:0}%";
        LedValue.Text = $"{LedSlider.Value * 10:0}%";
        AutoOffValue.Text = AutoOffNames[(int)AutoOffSlider.Value];
        // A screen reader reads the bare number: 5 for "30 min".
        System.Windows.Automation.AutomationProperties.SetHelpText(LedSlider, LedValue.Text);
        System.Windows.Automation.AutomationProperties.SetHelpText(AutoOffSlider, AutoOffValue.Text);
    }

    /// <summary>The transparency level only applies in Transparency mode.</summary>
    private void UpdateTransparencyEnabled()
    {
        bool on = NcTr.IsEnabled && NcTr.IsChecked == true;
        TrPanel.IsEnabled = on;
        TrPanel.Opacity = on ? 1 : 0.4;
    }

    private void OnNoise(object sender, RoutedEventArgs e)
    {
        UpdateTransparencyEnabled();
        if (_loading) return;
        var mode = sender == NcAnc ? NoiseMode.Anc : sender == NcTr ? NoiseMode.Transparency : NoiseMode.Off;
        (_noiseWriter ??= new LatestWriter(m => ApplyNoiseAsync((NoiseMode)m))).Post((int)mode);
    }

    private async Task ApplyNoiseAsync(NoiseMode mode)
    {
        _settingByHand++;
        try
        {
            if (!await RunDevice(async d => { await d.SetNoiseModeAsync(mode); _hs.Noise = mode; PublishHeadset(); }, save: _hs.Noise != mode)) return;
            SetByHandInGame(_session?.Noise, (int)mode); // not before: if it fails, the headset still has the game's
            RestartSaveTimer(); // only now is it the user's own
        }
        finally { _settingByHand--; }
    }

    private void OnTransparency(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UpdateSliderLabels();
        if (_loading) return;
        int v = (int)Math.Round(TrSlider.Value);
        _hs.Transparency = v;
        PublishHeadset();
        (_trWriter ??= new LatestWriter(x => RunDevice(d => d.SetTransparencyAsync(x)))).Post(v);
    }

    private void OnGain(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        (_gainWriter ??= new LatestWriter(high => RunDevice(d => d.SetGainAsync(high == 1)))).Post(sender == GainHigh ? 1 : 0);
    }

    private void OnMicVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UpdateSliderLabels();
        if (_loading) return;
        int p = (int)Math.Round(MicSlider.Value);
        if (p == _micPercent) return;
        _micPercent = p;
        _micTargetPercent = p;
        // Headset takes the next 10 % step up; Windows' mic level trims the rest, for 1 % steps.
        int step = MicLevel.HardwareStep(p);
        if (_dev is { } dev) _backup?.BeforeMicLevelChange(dev.ProductId, _micLevel.GetScalar());
        _lastWrite = Clock;
        if (step == _hs.MicVolume)
        {
            _micLevel.SetScalar(MicLevel.Trim(p));
            PublishHeadset();
            return;
        }
        // Gate Windows gain trim until the hardware step write confirms so a failed HID write doesn't mis-scale the mic.
        (_micWriter ??= new LatestWriter(async targetStep =>
        {
            if (!await RunDevice(d => d.SetMicVolumeAsync(targetStep))) return;
            if (_exiting) return;
            _hs.MicVolume = targetStep;
            int latest = _micTargetPercent;
            if (MicLevel.HardwareStep(latest) == targetStep) _micLevel.SetScalar(MicLevel.Trim(latest));
            PublishHeadset();
        })).Post(step);
    }

    private void OnSidetone(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        int v = Array.IndexOf(SidetoneButtons, sender);
        (_sidetoneWriter ??= new LatestWriter(ApplySidetoneAsync)).Post(v);
    }

    // What is already set is sent again, in case it isn't so, but needn't be written to flash again.
    private async Task ApplySidetoneAsync(int level)
    {
        _settingByHand++;
        try
        {
            if (!await RunDevice(async d => { await d.SetSidetoneAsync(level); _hs.Sidetone = level; PublishHeadset(); }, save: _hs.Sidetone != level)) return;
            SetByHandInGame(_session?.Sidetone, level);
            RestartSaveTimer();
        }
        finally { _settingByHand--; }
    }

    /// <summary>setAnc / setSidetone from a pipe client: same path as the app's own controls, so the UI moves too.</summary>
    internal async Task OnHeadsetCommandAsync(PipeCommand cmd, Action<string> reply)
    {
        if (_exiting) return;
        try
        {
            if (_dev != null)
            {
                if (cmd is PipeCommand.SetNoise n)
                {
                    WhileLoading(() => NoiseButton(n.Mode).IsChecked = true);
                    UpdateTransparencyEnabled();
                    await (_noiseWriter ??= new LatestWriter(m => ApplyNoiseAsync((NoiseMode)m))).PostAsync((int)n.Mode);
                }
                else if (cmd is PipeCommand.SetSidetone st)
                {
                    WhileLoading(() => SidetoneButtons[st.Level].IsChecked = true);
                    await (_sidetoneWriter ??= new LatestWriter(ApplySidetoneAsync)).PostAsync(st.Level);
                }
            }
            reply(_hs.ToJson());
        }
        catch (Exception ex) { App.Log(ex); }
    }

    private void OnLed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UpdateSliderLabels();
        if (_loading) return;
        (_ledWriter ??= new LatestWriter(x => RunDevice(d => d.SetMicLedAsync(x)))).Post((int)LedSlider.Value);
    }

    private void OnAutoOff(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UpdateSliderLabels();
        if (_loading) return;
        (_offWriter ??= new LatestWriter(x => RunDevice(d => d.SetAutoOffAsync(x)))).Post((int)AutoOffSlider.Value);
    }

    // ---------------------------------------------------------------------------------------
    // Windows volume bridge
    // ---------------------------------------------------------------------------------------

    private void OnPopupToggle(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        _settings.ShowVolumePopup = PopupCheck.IsChecked == true;
        _settings.Save();
    }

    private void OnBridgeToggle(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        _settings.VolumeBridge = BridgeCheck.IsChecked == true;
        _settings.Save();
        _bridge?.SetEnabled(_settings.VolumeBridge);
        ShowBridgeStatus();
        UpdateExitButton();
    }

}

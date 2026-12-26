using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using BaseDeck.Device;

namespace BaseDeck.UI;

/// <summary>What the tray pop-up shows. Null fields are unknown or not applicable.</summary>
public sealed record FlyoutState
{
    public bool Station { get; init; }
    /// <summary>The base station answers in a way this version doesn't know: show, but change nothing.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>The blind comparison is open: no other EQ can be chosen until it is closed.</summary>
    public bool BlindTest { get; init; }
    public bool HeadsetOn { get; init; }
    public int? Battery { get; init; }
    public bool Charging { get; init; }
    public int? Spare { get; init; }
    public int Volume { get; init; }
    public bool Muted { get; init; }
    public bool VolumeAvailable { get; init; }
    public int? MicVolume { get; init; }
    public bool MicMuted { get; init; }
    /// <summary>In Windows, not with the headset's button.</summary>
    public bool MicMutedHere { get; init; }
    public NoiseMode? Noise { get; init; }
    public int? Transparency { get; init; }
    public int? Sidetone { get; init; }
    public IReadOnlyList<(string Key, string Name)> Favorites { get; init; } = [];
    /// <summary>Key of the favourite that is playing, if any.</summary>
    public string? ActiveKey { get; init; }
    public string EqName { get; init; } = "";

    // For a headset that is only read. Facts null means the Nova Pro Wireless with its controls.
    public IReadOnlyList<(string Label, string Text)>? Facts { get; init; }
    public string Title { get; init; } = "";
    public string Status { get; init; } = "";
    /// <summary>What to say instead of "75%"; empty for a headset without a battery.</summary>
    public string? BatteryText { get; init; }
    /// <summary>Game/chat mix, -100 (game) to 100 (chat); null while it isn't used.</summary>
    public int? Mix { get; init; }
}

/// <summary>
/// Tray pop-up in the style of Windows 11 Quick Settings: acrylic transient surface, 8 px corners,
/// slides in from the taskbar. Raises requests; MainWindow applies them through its own controls.
/// </summary>
public partial class TrayFlyout : Window
{
    private bool _setting;
    private bool _allowClose;
    private double _targetTop;
    private string? _lastFavSignature;
    private object? _lastPower;
    private long _hiddenAt = long.MinValue / 2;

    /// <summary>Hidden a moment ago because something else was clicked.</summary>
    public bool JustHidden => Environment.TickCount64 - _hiddenAt < 200;

    public event Action<int>? VolumeRequested;
    public event Action? MuteToggled;
    public event Action<int>? MicRequested;
    public event Action? MicMuteToggled;
    public event Action<int>? MixRequested;
    public event Action<NoiseMode>? NoiseRequested;
    public event Action<int>? TransparencyRequested;
    public event Action<int>? SidetoneRequested;
    public event Action<string>? PresetRequested;
    public event Action? OpenRequested;

    public TrayFlyout()
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        AppIcon.Source = TrayIcon.Image(64);
        // Client area covers the whole window, so DWM draws the acrylic backdrop, rounded corners and border.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(-1),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });
        SourceInitialized += (_, _) => ApplyBackdrop();
        Theme.Changed += ApplyBackdrop;
        Closed += (_, _) => Theme.Changed -= ApplyBackdrop;
        Deactivated += (_, _) => { _hiddenAt = Environment.TickCount64; Hide(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        foreach (var s in new[] { VolSlider, MicSlider, TrSlider, MixSlider })
            s.PreviewMouseLeftButtonDown += GrabAnywhere;
        foreach (var s in new[] { VolSlider, MicSlider, TrSlider, MixSlider })
            s.PreviewMouseWheel += (o, e) => { var sl = (Slider)o; sl.Value = Math.Clamp(sl.Value + Math.Sign(e.Delta) * sl.SmallChange, sl.Minimum, sl.Maximum); e.Handled = true; };
        VolSlider.SmallChange = 2; MicSlider.SmallChange = 2; TrSlider.SmallChange = 1;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    // ----------------------------------------------------------------------------------- state

    private string? _lastFacts;

    private void ShowFacts(FlyoutState s, IReadOnlyList<(string Label, string Text)> facts)
    {
        TitleText.Text = s.Title;
        StatusDot.Use(System.Windows.Shapes.Shape.FillProperty, s.HeadsetOn ? "Good" : s.Station ? "Warn" : "Bad");
        StatusText.Text = s.Status;
        string now = string.Join("\n", facts) + s.Battery + s.BatteryText + s.Charging + s.Spare + s.HeadsetOn;
        if (now == _lastFacts) return;
        _lastFacts = now;
        _lastPower = null;
        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        foreach (var (label, text) in facts)
        {
            int row = Facts.RowDefinitions.Count;
            Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 0, 16, 6) };
            name.Use(TextBlock.ForegroundProperty, "Dim");
            var value = new TextBlock { Text = text, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetRow(name, row); Grid.SetRow(value, row); Grid.SetColumn(value, 1);
            Facts.Children.Add(name);
            Facts.Children.Add(value);
        }
        BatteryPanel.Children.Clear();
        if (s.BatteryText != "") BatteryPanel.Children.Add(BatteryBadge.Create("", s.HeadsetOn ? s.Battery : null, s.HeadsetOn && s.Charging, s.HeadsetOn ? s.BatteryText : s.Station ? "Headset is off" : "—"));
        if (s.Spare is int spare)
        {
            BatteryPanel.Children.Add(new FrameworkElement { Width = 16 });
            BatteryPanel.Children.Add(BatteryBadge.Create("Base station", spare, true, null));
        }
        if (IsVisible) Reposition();
    }

    public void Update(FlyoutState s)
    {
        Facts.Visibility = s.Facts != null ? Visibility.Visible : Visibility.Collapsed;
        Controls.Visibility = s.Facts == null ? Visibility.Visible : Visibility.Collapsed;
        if (s.Facts != null) { ShowFacts(s, s.Facts); return; }
        TitleText.Text = "Arctis Nova Pro Wireless";
        _lastFacts = null;
        var prevTrVis = TrRow.Visibility;
        var prevFavHintVis = FavHint.Visibility;
        var prevMixVis = MixRow.Visibility;
        bool layoutChanged;
        _setting = true;
        try
        {
            bool live = s.Station && s.HeadsetOn, canSet = live && !s.ReadOnly;
            StatusDot.Use(System.Windows.Shapes.Shape.FillProperty, s.Station ? (s.HeadsetOn ? "Good" : "Warn") : "Bad");
            StatusText.Text = !s.Station ? "Base station not found" : s.ReadOnly ? "Read-only" : s.HeadsetOn ? "Connected" : "Headset is off";

            VolSlider.IsEnabled = MuteBtn.IsEnabled = s.Station && s.VolumeAvailable && !s.ReadOnly;
            FavPanel.IsEnabled = !s.ReadOnly;
            SetSlider(VolSlider, s.Volume);
            if (!VolSlider.IsMouseCaptureWithin) VolText.Text = !s.Station ? "–" : s.Muted ? "Muted" : $"{s.Volume}%";
            VolIcon.Text = s.Muted || s.Volume == 0 ? "" : s.Volume < 34 ? "" : s.Volume < 67 ? "" : "";
            MuteBtn.ToolTip = s.Muted ? "Unmute" : "Mute";
            System.Windows.Automation.AutomationProperties.SetName(MuteBtn, s.Muted ? "Unmute sound" : "Mute sound");

            MicSlider.IsEnabled = canSet;
            bool micMuted = live && s.MicMuted;
            bool stuck = micMuted && !s.MicMutedHere;
            MicMuteBtn.IsEnabled = canSet && !stuck;
            MicIcon.Text = micMuted ? "\uEC54" : "\uE720";
            MicIcon.Use(TextBlock.ForegroundProperty, micMuted ? "Warn" : "Fg");
            MicMuteBtn.ToolTip = stuck ? "Muted on the headset. Press the headset's mute button to unmute." : micMuted ? "Unmute microphone" : "Mute microphone";
            System.Windows.Automation.AutomationProperties.SetName(MicMuteBtn, micMuted ? "Unmute microphone" : "Mute microphone");
            if (s.MicVolume is int mv) SetSlider(MicSlider, mv);
            if (!MicSlider.IsMouseCaptureWithin) MicText.Text = live && s.MicVolume is int m ? $"{m}%" : "–";

            // Works on Windows' volumes, so whatever the headset does.
            MixRow.Visibility = s.Mix != null ? Visibility.Visible : Visibility.Collapsed;
            if (s.Mix is int mix) SetSlider(MixSlider, mix);

            // Each gets its value once: off and on again would be news to a screen reader every time.
            foreach (var (rb, mode) in new[] { (NcOff, NoiseMode.Off), (NcTr, NoiseMode.Transparency), (NcAnc, NoiseMode.Anc) }) { rb.IsEnabled = canSet; rb.IsChecked = s.Noise == mode; }
            TrRow.Visibility = s.Noise == NoiseMode.Transparency ? Visibility.Visible : Visibility.Collapsed;
            TrSlider.IsEnabled = canSet;
            if (s.Transparency is int t) SetSlider(TrSlider, t);
            if (!TrSlider.IsMouseCaptureWithin) TrText.Text = s.Transparency is int tt ? $"{tt}" : "";

            var st = new[] { St0, St1, St2, St3 };
            for (int i = 0; i < st.Length; i++) { st[i].IsEnabled = canSet; st[i].IsChecked = s.Sidetone == i; }

            EqNow.Text = s.EqName;
            // This runs several times a second: rebuild buttons only when the list changes, or a click in progress is lost.
            string favSig = string.Join("\0", s.Favorites.Select(f => $"{f.Key}\u0001{f.Name}"));
            bool favChanged = favSig != _lastFavSignature;
            _lastFavSignature = favSig;
            if (favChanged)
            {
                FavPanel.Children.Clear();
                foreach (var (key, name) in s.Favorites)
                {
                    var chip = new RadioButton { Content = name, Style = (Style)FindResource("FavChip"), GroupName = "ffav", Tag = key, ToolTip = name };
                    chip.Click += (o, _) => PresetRequested?.Invoke((string)((RadioButton)o).Tag);
                    FavPanel.Children.Add(chip);
                }
            }
            foreach (RadioButton chip in FavPanel.Children)
            {
                chip.IsEnabled = s.Station && !s.BlindTest;
                if (!chip.IsPressed) chip.IsChecked = (string)chip.Tag == s.ActiveKey;
            }
            FavHint.Visibility = s.Favorites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var power = (live, live ? s.Battery : null, live && s.Charging, s.Station, s.Station ? s.Spare : null);
            if (!power.Equals(_lastPower))
            {
                _lastPower = power;
                BatteryPanel.Children.Clear();
                BatteryPanel.Children.Add(BatteryBadge.Create("", live ? s.Battery : null, live && s.Charging,
                    live ? null : s.Station ? "Headset is off" : "—"));
                if (s.Station && s.Spare is int sp)
                {
                    BatteryPanel.Children.Add(new FrameworkElement { Width = 16 });
                    BatteryPanel.Children.Add(BatteryBadge.Create("Base station", sp, true, null)); // the slot charges it
                }
            }
            layoutChanged = TrRow.Visibility != prevTrVis || FavHint.Visibility != prevFavHintVis || MixRow.Visibility != prevMixVis || favChanged;
        }
        finally { _setting = false; }
        if (layoutChanged && IsVisible) Reposition();
    }

    /// <summary>Don't move a slider the user is dragging: device echoes lag behind and would make it jump.</summary>
    private static void SetSlider(Slider slider, double value)
    {
        if (!slider.IsMouseCaptureWithin) slider.Value = value;
    }

    /// <summary>
    /// Press anywhere on a slider and drag, like Windows' own sliders: jump the thumb to the pointer and hand the press
    /// to the thumb, so the drag (and its mouse capture) starts at once instead of a separate click-to-move.
    /// </summary>
    private static void GrabAnywhere(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        if (slider.Template.FindName("PART_Track", slider) is not Track { Thumb: { } thumb } track || thumb.IsMouseOver) return;
        double value = track.ValueFromPoint(e.GetPosition(track));
        if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
            value = slider.Minimum + Math.Round((value - slider.Minimum) / slider.TickFrequency) * slider.TickFrequency;
        slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
        slider.UpdateLayout();
        thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = thumb,
        });
        e.Handled = true;
    }

    // ----------------------------------------------------------------------------------- input

    private void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        VolText.Text = $"{e.NewValue:0}%";
        if (!_setting) VolumeRequested?.Invoke((int)Math.Round(e.NewValue));
    }

    private void OnMute(object sender, RoutedEventArgs e) => MuteToggled?.Invoke();
    private void OnMicMute(object sender, RoutedEventArgs e) => MicMuteToggled?.Invoke();

    private void OnMic(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        MicText.Text = $"{e.NewValue:0}%";
        if (!_setting) MicRequested?.Invoke((int)Math.Round(e.NewValue));
    }

    private void OnMix(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_setting) return;
        int position = Audio.MixCore.Snap(e.NewValue);
        if (position != e.NewValue) { _setting = true; MixSlider.Value = position; _setting = false; }
        MixRequested?.Invoke(position);
    }

    private void OnNoise(object sender, RoutedEventArgs e)
    {
        TrRow.Visibility = sender == NcTr ? Visibility.Visible : Visibility.Collapsed;
        if (_setting) return;
        NoiseRequested?.Invoke(sender == NcAnc ? NoiseMode.Anc : sender == NcTr ? NoiseMode.Transparency : NoiseMode.Off);
        Reposition(); // the transparency row changes the height
    }

    private void OnTransparency(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        int level = (int)Math.Round(e.NewValue);
        TrText.Text = $"{level}";
        if (!_setting) TransparencyRequested?.Invoke(level);
    }

    private void OnSidetone(object sender, RoutedEventArgs e)
    {
        if (_setting) return;
        SidetoneRequested?.Invoke(Array.IndexOf(new[] { St0, St1, St2, St3 }, sender));
    }

    private void OnOpen(object sender, RoutedEventArgs e) { Hide(); OpenRequested?.Invoke(); }

    // ----------------------------------------------------------------------------------- show

    /// <summary>The corner of the screen it was opened in.</summary>
    private (bool Left, bool Top) _corner;

    /// <summary>
    /// Where the clock and the icons are. A pointer on the taskbar has just clicked there. Inside the work area
    /// (for example in the Windows 10/11 overflow menu or via keyboard), fall back to whichever edge hosts the taskbar.
    /// </summary>
    internal static (bool Left, bool Top) CornerOf(MonitorHelper.RectPx work, (int X, int Y)? pointer, bool rightToLeft) =>
        CornerOf(work, work, pointer, rightToLeft);

    internal static (bool Left, bool Top) CornerOf(MonitorHelper.RectPx monitor, MonitorHelper.RectPx work, (int X, int Y)? pointer, bool rightToLeft)
    {
        if (pointer is var (x, y) && (x < work.Left || x >= work.Right || y < work.Top || y >= work.Bottom))
            return (x < (work.Left + work.Right) / 2, y < (work.Top + work.Bottom) / 2);
        if (work.Top > monitor.Top) return (rightToLeft, true);     // taskbar at top (Win10 overflow / keyboard)
        if (work.Left > monitor.Left) return (true, false);         // taskbar on left
        if (work.Right < monitor.Right) return (false, false);      // taskbar on right
        return (rightToLeft, false);
    }

    private double LeftIn(double workLeft, double workRight, double width) => _corner.Left ? workLeft + 12 : Math.Max(workLeft + 12, workRight - width - 12);
    private double TopIn(double workTop, double workBottom) => _corner.Top ? workTop + 12 : Math.Max(workTop + 12, workBottom - ActualHeight - 12);

    public void ShowNearTray()
    {
        var mon = MonitorHelper.FromCursor();
        _corner = CornerOf(mon.EffectiveBounds, mon.Work, MonitorHelper.Cursor(), System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft);
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (MonitorHelper.GetMonitorHandle(hwnd) != mon.Handle)
            MonitorHelper.MoveToMonitor(hwnd, mon.Work.Left + 16, mon.Work.Top + 16);

        BeginAnimation(TopProperty, null);
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;

        var preDpi = VisualTreeHelper.GetDpi(this);
        Left = LeftIn(mon.Work.Left / preDpi.DpiScaleX, mon.Work.Right / preDpi.DpiScaleX, Width);
        Top = mon.Work.Top / preDpi.DpiScaleY + 12;

        if (!IsVisible) Show();
        UpdateLayout();

        var dpi = VisualTreeHelper.GetDpi(this);
        double workLeft = mon.Work.Left / dpi.DpiScaleX;
        double workTop = mon.Work.Top / dpi.DpiScaleY;
        double workRight = mon.Work.Right / dpi.DpiScaleX;
        double workBottom = mon.Work.Bottom / dpi.DpiScaleY;
        LimitHeight(workBottom - workTop);
        UpdateLayout();
        double width = ActualWidth > 0 ? ActualWidth : Width;
        Left = LeftIn(workLeft, workRight, width);
        _targetTop = TopIn(workTop, workBottom);
        double start = _targetTop + (_corner.Top ? -16 : 16);
        Top = start;
        Activate();

        // Slide in and fade in, like Windows' own flyouts, unless animations are switched off in Windows.
        if (SystemParameters.ClientAreaAnimation)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(TopProperty, new DoubleAnimation(start, _targetTop, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.Stop });
        }
        Top = _targetTop;
        Opacity = 1;
    }

    /// <summary>Not higher than the screen: with many favourites the part above the battery scrolls.</summary>
    internal void LimitHeight(double workArea) => MaxHeight = Math.Max(200, workArea - 24);

    private void Reposition()
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            var mon = MonitorHelper.FromWindow(hwnd);
            var dpi = VisualTreeHelper.GetDpi(this);
            double workTop = mon.Work.Top / dpi.DpiScaleY;
            double workBottom = mon.Work.Bottom / dpi.DpiScaleY;
            LimitHeight(workBottom - workTop);
            UpdateLayout();
            _targetTop = TopIn(workTop, workBottom);
            BeginAnimation(TopProperty, null);
            Top = _targetTop;
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ----------------------------------------------------------------------------------- backdrop

    internal void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        // Tool window: no Alt+Tab entry.
        SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x80);
        int round = 2, acrylic = 3;
        Theme.ApplyDarkTitleBar(hwnd, !Theme.HighContrast);
        bool rounded = !Theme.HighContrast && DwmSetWindowAttribute(hwnd, 33, ref round, 4) == 0;   // DWMWA_WINDOW_CORNER_PREFERENCE = round (8 px)
        bool ok = !Theme.HighContrast && DwmSetWindowAttribute(hwnd, 38, ref acrylic, 4) == 0;      // DWMWA_SYSTEMBACKDROP_TYPE = transient (acrylic)
        if (ok && HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } ct })
        {
            ct.BackgroundColor = Colors.Transparent;
            Root.Use(Border.BackgroundProperty, "Fly");
        }
        else Root.Use(Border.BackgroundProperty, "Panel"); // Win10 or High Contrast: solid surface
        // Win11 DWM draws a frame around acrylic rounded popups; on Win10 and High Contrast we draw our own crisp border.
        if (rounded && ok)
        {
            Root.BorderThickness = new Thickness(0);
        }
        else
        {
            Root.BorderThickness = new Thickness(1);
            Root.Use(Border.BorderBrushProperty, Theme.HighContrast ? "Edge" : "TipLine");
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}

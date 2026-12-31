using System.Windows;
using System.Windows.Threading;
using BaseDeck.Device;
using Forms = System.Windows.Forms;

namespace BaseDeck.UI;

// The tray icon: what it says when pointed at, its menu, and low-battery messages.
public partial class MainWindow
{
    private readonly BatteryAlert _batteryAlert = new();
    private bool _flyoutWasOpen;
    private DispatcherTimer? _trayClickTimer;
    private System.Drawing.Font? _trayBoldFont;

    private void CreateTray()
    {
        var tray = _tray = new Forms.NotifyIcon { Text = "BaseDeck" };
        _trayIcon = new TrayBatteryIcon(i => tray.Icon = i, _services.TraySize);
        _traySizeLater.Tick += (_, _) => { _traySizeLater.Stop(); ShowTrayBattery(); };
        ShowTrayBattery();
        _tray.Visible = true;
        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, e) => { FillTrayMenu(menu.Items); ApplyTrayMenuTheme(menu); e.Cancel = false; };
        ApplyTrayMenuTheme(menu);
        FillTrayMenu(menu.Items);
        Theme.Changed += UpdateTrayMenuTheme;
        _tray.ContextMenuStrip = menu;
        _trayClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(Forms.SystemInformation.DoubleClickTime / 2, 180, 250)) };
        _trayClickTimer.Tick += (_, _) => { _trayClickTimer.Stop(); if (!_exiting) ShowFlyout(); };
        // Pressing the icon takes the focus from the pop-up, which hides it: then the click means "close", not "open again".
        _tray.MouseDown += (_, _) => _flyoutWasOpen = _flyout is { } f && (f.IsVisible || f.JustHidden);
        _tray.MouseClick += (_, a) =>
        {
            if (a.Button != Forms.MouseButtons.Left || _flyoutWasOpen) return;
            _trayClickTimer.Stop();
            _trayClickTimer.Start();
        };
        _tray.MouseDoubleClick += (_, a) =>
        {
            if (a.Button != Forms.MouseButtons.Left) return;
            _trayClickTimer.Stop();
            if (_flyout is { IsVisible: true }) _flyout.Hide();
            ShowFromTray();
        };
        ShowTrayText();
    }

    private void UpdateTrayMenuTheme()
    {
        if (_tray?.ContextMenuStrip is { } menu) ApplyTrayMenuTheme(menu);
    }

    private static void ApplyTrayMenuTheme(Forms.ContextMenuStrip menu)
    {
        if (Theme.HighContrast)
        {
            menu.RenderMode = Forms.ToolStripRenderMode.System;
            menu.ResetBackColor();
            menu.ResetForeColor();
            foreach (Forms.ToolStripItem item in menu.Items) item.ResetForeColor();
            return;
        }
        menu.Renderer = DarkTrayRenderer.Instance;
        menu.BackColor = DarkTrayColors.Back;
        menu.ForeColor = DarkTrayColors.Text;
        foreach (Forms.ToolStripItem item in menu.Items)
            item.ForeColor = item.Enabled ? DarkTrayColors.Text : DarkTrayColors.Disabled;
    }

    private sealed class DarkTrayColors : Forms.ProfessionalColorTable
    {
        public static readonly System.Drawing.Color Back = System.Drawing.Color.FromArgb(0x2B, 0x2F, 0x38);
        public static readonly System.Drawing.Color Border = System.Drawing.Color.FromArgb(0x3A, 0x40, 0x4B);
        public static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(0x28, 0x60, 0xCC);
        public static readonly System.Drawing.Color Text = System.Drawing.Color.FromArgb(0xE8, 0xEA, 0xED);
        public static readonly System.Drawing.Color Disabled = System.Drawing.Color.FromArgb(0x8B, 0x93, 0xA1);

        public override System.Drawing.Color ToolStripDropDownBackground => Back;
        public override System.Drawing.Color ImageMarginGradientBegin => Back;
        public override System.Drawing.Color ImageMarginGradientMiddle => Back;
        public override System.Drawing.Color ImageMarginGradientEnd => Back;
        public override System.Drawing.Color MenuBorder => Border;
        public override System.Drawing.Color MenuItemBorder => Hover;
        public override System.Drawing.Color MenuItemSelected => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override System.Drawing.Color SeparatorDark => Border;
        public override System.Drawing.Color SeparatorLight => Back;
        public override System.Drawing.Color CheckBackground => Hover;
        public override System.Drawing.Color CheckSelectedBackground => Hover;
    }

    private sealed class DarkTrayRenderer() : Forms.ToolStripProfessionalRenderer(new DarkTrayColors())
    {
        public static readonly DarkTrayRenderer Instance = new();
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? DarkTrayColors.Disabled : e.Item.Selected ? System.Drawing.Color.White : DarkTrayColors.Text;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using var pen = new System.Drawing.Pen(System.Drawing.Color.White, 1.8f);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen, [new(r.Left + 3, r.Top + r.Height / 2), new(r.Left + r.Width / 2 - 1, r.Bottom - 4), new(r.Right - 3, r.Top + 4)]);
        }
    }

    /// <summary>The menu does with a right-click, or from the keyboard, what is needed most without opening anything.</summary>
    internal void FillTrayMenu(Forms.ToolStripItemCollection items)
    {
        foreach (var old in items.Cast<Forms.ToolStripItem>().ToList()) { items.Remove(old); old.Dispose(); }
        Forms.ToolStripMenuItem Add(string text, bool on, bool enabled, Action click)
        {
            var i = new Forms.ToolStripMenuItem(text.Replace("&", "&&")) { Checked = on, Enabled = enabled };
            i.Click += (_, _) => click();
            items.Add(i);
            return i;
        }

        var open = Add("Open BaseDeck", false, true, ShowFromTray);
        if (_trayBoldFont == null || _trayBoldFont.FontFamily.Name != open.Font.FontFamily.Name || _trayBoldFont.Size != open.Font.Size)
        {
            _trayBoldFont?.Dispose();
            _trayBoldFont = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
        }
        open.Font = _trayBoldFont;
        items.Add(new Forms.ToolStripSeparator());

        if (_shownModel != null)
        {
            if (AddVoice()) items.Add(new Forms.ToolStripSeparator());
            AddExit();
            return;
        }
        bool station = _dev is { ReadOnlyReason: null } && _hs.Station;
        bool live = station && _headsetOn;
        Add("Mute sound", _bridge?.IsMuted == true, station && _bridge != null, () => _bridge?.ToggleMute());
        AddVoice();
        items.Add(new Forms.ToolStripSeparator());
        foreach (var (mode, name) in new[] { (NoiseMode.Off, "Noise control off"), (NoiseMode.Transparency, "Transparency"), (NoiseMode.Anc, "Noise canceling") })
            Add(name, live && _hs.Noise == mode, live, () => NoiseButton(mode).IsChecked = true);

        var favourites = _presets.Where(p => p.IsFavorite).Take(12).ToList();
        if (favourites.Count > 0) items.Add(new Forms.ToolStripSeparator());
        foreach (var p in favourites) Add(p.Name, _soundSlot == StationProtocol.CustomSlot && _current == p, station && !_blindTest, () => Play(p));

        if (_games.Active is { } game)
        {
            items.Add(new Forms.ToolStripSeparator());
            Add($"Profile for {ShortName(game)}", !_games.Paused, true, () => PauseGame(!_games.Paused));
        }

        items.Add(new Forms.ToolStripSeparator());
        AddExit();

        bool AddVoice()
        {
            if (_settings.Voice is not { Used: true } voice) return false;
            Add("Voice processing for other programs", voice.On, true, ToggleVoice);
            return true;
        }
        void AddExit() => Add(_settings.Voice.On ? "Exit BaseDeck (stops mic routing)" : "Exit", false, true, () => (System.Windows.Application.Current as App)?.Quit());
    }

    internal string TrayText()
    {
        if (_shownModel is { } model) return ModelTrayText(model) + VoiceTrayText();
        if (_dev == null || !_hs.Station) return "BaseDeck\nBase station not connected" + VoiceTrayText();
        string battery = _headsetOn ? $"Headset {_hs.Battery}%{(_hs.Charging == true ? ", charging" : "")}" : "Headset is off";
        if (_hs is { SpareKnown: true, Spare: int spare }) battery += $" · spare {spare}%";
        string volume = _bridge is { Known: true } b ? b.IsMuted ? "\nMuted" : $"\nVolume {b.Percent}%" : "";
        string mic = _headsetOn && MicIsMuted ? volume.Length > 0 ? " · mic muted" : "\nMic muted" : "";
        string game = _games.Playing is { } g ? $"\nProfile: {ShortName(g)}" : "";
        string mix = _mix != 0 ? "\n" + MixText : "";
        return $"BaseDeck\n{battery}{volume}{mic}{mix}{game}{VoiceTrayText()}";
    }

    private void ShowTrayText()
    {
        if (_tray == null) return;
        var text = TrayText();
        if (text.Length > 127) text = text[..126] + "…"; // Windows' limit; longer ones throw
        if (_tray.Text != text) _tray.Text = text;
        ShowTrayBattery();
    }

    private TrayBatteryIcon? _trayIcon;

    /// <summary>What the icon shows: the level while a headset that tells it is on, otherwise nothing.</summary>
    internal (int? Percent, bool Charging) TrayBattery => _settings.TrayBattery && _headsetOn && _hs.Battery is int level ? (level, _hs.Charging == true) : (null, false);

    /// <summary>What is really in the tray, for the tests.</summary>
    internal (int? Percent, bool Charging, int Size)? TrayIconShown => _trayIcon?.Shown;

    private void ShowTrayBattery() { var (percent, charging) = TrayBattery; _trayIcon?.Show(percent, charging); }

    private readonly DispatcherTimer _traySizeLater = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>
    /// The taskbar's screen may have another scale. Now, and once more a second after the last of these messages: they come in bursts,
    /// and the taskbar itself can be later than they are.
    /// </summary>
    private void LookAtTraySize()
    {
        if (_exiting || _trayIcon == null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowTrayBattery);
        _traySizeLater.Stop();
        _traySizeLater.Start();
    }

    private void OnTrayBatteryToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.TrayBattery = TrayBatteryCheck.IsChecked == true;
        _settings.Save();
        ShowTrayBattery();
    }

    private void CheckLowBattery(int battery, int? spare, bool online, bool charging, string? amount = null, bool swappable = true)
    {
        var text = _batteryAlert.Check(battery, spare, online, charging, amount, swappable);
        if (text != null && _settings.LowBatteryAlert) Warn("Headset battery is low", text);
    }

    /// <summary>A message from Windows. While a game fills the screen Windows keeps that back, so the volume pop-up says it too.</summary>
    private void Warn(string title, string text)
    {
        _tray?.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.Warning);
        if (_services.FullScreen()) PopUp(title, text);
    }
    /// <summary>Replaced in tests, which show nothing on the screen.</summary>
    internal Action<string, string> PopUp;
}

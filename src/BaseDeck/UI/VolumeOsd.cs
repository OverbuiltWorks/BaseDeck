using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BaseDeck.UI;

/// <summary>Small volume indicator shown when the volume keys drive the base station. Also says what can't wait until a game is over.</summary>
public sealed class VolumeOsd : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Border _fill;
    private readonly TextBlock _label, _text;
    private readonly Grid _track;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(1.4) };
    private long _priorityUntilTick;
    internal bool ShowingPriorityMessage => IsVisible && Environment.TickCount64 < _priorityUntilTick;
    internal string CurrentLabel => _label.Text;
    internal string CurrentText => _text.Text;

    public VolumeOsd()
    {
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Width = 260; Height = 64;
        ResizeMode = ResizeMode.NoResize;

        _label = new TextBlock { FontSize = 13, Margin = new Thickness(0, 0, 0, 8) };
        _label.Use(TextBlock.ForegroundProperty, "Fg");
        _fill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Height = 6 };
        _fill.Use(Border.BackgroundProperty, "Accent");
        _track = new Grid { Height = 6, Width = 220 };
        var rail = new Border { CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
        rail.Use(Border.BackgroundProperty, "FlyTrack");
        _track.Children.Add(rail);
        _track.Children.Add(_fill);
        _text = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        _text.Use(TextBlock.ForegroundProperty, "Fg");
        var stack = new StackPanel { Margin = new Thickness(20, 12, 20, 12) };
        stack.Children.Add(_label);
        stack.Children.Add(_track);
        stack.Children.Add(_text);
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = stack };
        card.Use(Border.BackgroundProperty, "Osd");
        card.Use(Border.BorderBrushProperty, "TipLine");
        Content = card;
        SourceInitialized += (_, _) => ApplyWindowStyles();
        Closed += (_, _) => _hide.Stop();
        _hide.Tick += (_, _) => { _hide.Stop(); _priorityUntilTick = 0; Hide(); };
    }

    public void ShowLevel(int percent, bool muted)
    {
        if (ShowingPriorityMessage) return;
        _label.Text = muted ? "Headset  ·  muted" : $"Headset  ·  {percent}%";
        _fill.Width = muted ? 0 : 220 * Math.Clamp(percent, 0, 100) / 100.0;
        Lay(message: false);
        Appear(1.4);
    }

    public void ShowMessage(string title, string text)
    {
        Fill(title, text);
        _priorityUntilTick = Environment.TickCount64 + 7000;
        Appear(7);
    }

    /// <summary>What a hotkey did: gone as quickly as a volume level, and never in place of something more important.</summary>
    public void ShowBrief(string title, string text)
    {
        if (ShowingPriorityMessage) return;
        Fill(title, text);
        Appear(1.8);
    }

    internal void Fill(string title, string text)
    {
        _label.Text = title;
        _text.Text = text;
        Lay(message: true);
    }

    private void Lay(bool message)
    {
        _label.FontWeight = message ? FontWeights.SemiBold : FontWeights.Normal;
        _track.Visibility = message ? Visibility.Collapsed : Visibility.Visible;
        _text.Visibility = message ? Visibility.Visible : Visibility.Collapsed;
        Width = message ? 340 : 260;
        ((UIElement)Content).Measure(new Size(Width, double.PositiveInfinity));
        Height = message ? Math.Ceiling(((UIElement)Content).DesiredSize.Height) : 64;
    }

    private void Appear(double seconds)
    {
        var mon = MonitorHelper.FromForegroundOrCursor();
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (MonitorHelper.GetMonitorHandle(hwnd) != mon.Handle)
            MonitorHelper.MoveToMonitor(hwnd, mon.Work.Left + 16, mon.Work.Top + 16);

        PositionOn(mon);
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            PositionOn(mon);
            Opacity = 1;
        }
        _hide.Stop();
        _hide.Interval = TimeSpan.FromSeconds(seconds);
        _hide.Start();
    }

    private void PositionOn(MonitorHelper.MonitorInfo mon)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double workLeft = mon.Work.Left / dpi.DpiScaleX;
        double workWidth = mon.Work.Width / dpi.DpiScaleX;
        double workTop = mon.Work.Top / dpi.DpiScaleY;
        double workBottom = mon.Work.Bottom / dpi.DpiScaleY;
        Left = workLeft + (workWidth - Width) / 2;
        Top = Math.Max(workTop + 12, workBottom - Height - 60);
    }

    private void ApplyWindowStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}

internal static class MonitorHelper
{
    public readonly record struct MonitorInfo(IntPtr Handle, RectPx Work, RectPx Bounds = default)
    {
        public RectPx EffectiveBounds => Bounds.Width > 0 && Bounds.Height > 0 ? Bounds : Work;
    }
    public readonly record struct RectPx(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    private const uint MONITOR_DEFAULTTONULL = 0;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    /// <summary>Monitor hosting the foreground app/game window, falling back to cursor monitor when none or on the shell desktop/taskbar.</summary>
    public static MonitorInfo FromForegroundOrCursor()
    {
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && IsWindowVisible(fg) && !IsShellWindow(fg))
        {
            var hMon = MonitorFromWindow(fg, MONITOR_DEFAULTTONULL);
            if (hMon != IntPtr.Zero) return Describe(hMon);
        }
        return FromCursor();
    }

    private static bool IsShellWindow(IntPtr hwnd)
    {
        Span<char> buf = stackalloc char[64];
        int len = GetClassNameW(hwnd, ref MemoryMarshal.GetReference(buf), buf.Length);
        if (len <= 0) return false;
        var name = buf[..len];
        return name.SequenceEqual("Progman") || name.SequenceEqual("WorkerW") || name.SequenceEqual("Shell_TrayWnd") || name.SequenceEqual("Shell_SecondaryTrayWnd");
    }

    public static MonitorInfo FromCursor()
    {
        IntPtr hMon = GetCursorPos(out var pt)
            ? MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST)
            : MonitorFromWindow(GetForegroundWindow(), MONITOR_DEFAULTTOPRIMARY);
        return Describe(hMon);
    }

    /// <summary>True if the given DIP window rectangle has meaningful visible area on any connected monitor's work area.</summary>
    public static bool IntersectsWorkArea(Rect rect, DpiScale dpi)
    {
        var left = (int)Math.Round(rect.Left * dpi.DpiScaleX);
        var top = (int)Math.Round(rect.Top * dpi.DpiScaleY);
        var right = (int)Math.Round(rect.Right * dpi.DpiScaleX);
        var bottom = (int)Math.Round(rect.Bottom * dpi.DpiScaleY);
        var pt = new POINT { X = (left + right) / 2, Y = top + Math.Min(30, Math.Max(1, (bottom - top) / 2)) };
        var hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONULL);
        if (hMon == IntPtr.Zero) return false;
        var work = Describe(hMon).Work;
        int ix = Math.Min(right, work.Right) - Math.Max(left, work.Left);
        int iy = Math.Min(bottom, work.Bottom) - Math.Max(top, work.Top);
        return ix >= 120 && iy >= 80;
    }

    /// <summary>Where the mouse pointer is; null when Windows doesn't tell.</summary>
    public static (int X, int Y)? Cursor() => GetCursorPos(out var pt) ? (pt.X, pt.Y) : null;

    public static MonitorInfo FromWindow(IntPtr hwnd) =>
        Describe(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));

    /// <summary>The room on the screen that most of a window is on, without the taskbar, in the window's own units.</summary>
    public static Size? RoomFor(Window w)
    {
        var work = FromWindow(new WindowInteropHelper(w).Handle).Work;
        var dpi = VisualTreeHelper.GetDpi(w);
        return new(work.Width / dpi.DpiScaleX, work.Height / dpi.DpiScaleY);
    }

    public static IntPtr GetMonitorHandle(IntPtr hwnd) =>
        MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);

    public static void MoveToMonitor(IntPtr hwnd, int xPx, int yPx) =>
        SetWindowPos(hwnd, IntPtr.Zero, xPx, yPx, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

    private static MonitorInfo Describe(IntPtr hMon)
    {
        if (hMon == IntPtr.Zero) hMon = MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
            return new MonitorInfo(hMon,
                new RectPx(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                new RectPx(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom));
        var wa = SystemParameters.WorkArea;
        var r = new RectPx((int)wa.Left, (int)wa.Top, (int)wa.Right, (int)wa.Bottom);
        return new MonitorInfo(hMon, r, r);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, ref char name, int maxCount);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

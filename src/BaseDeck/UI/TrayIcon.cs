using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace BaseDeck.UI;

/// <summary>The app icon (Assets/BaseDeck.ico, also the exe's icon) for the tray and the window.</summary>
internal static class TrayIcon
{
    private static Stream Open() =>
        typeof(TrayIcon).Assembly.GetManifestResourceStream("BaseDeck.ico") ?? throw new InvalidOperationException("Icon resource missing.");

    /// <summary>The standard icon, at the size the taskbar shows it.</summary>
    public static Icon Create(int? size = null)
    {
        using var s = Open();
        int px = size ?? TraySize();
        return new Icon(s, px, px);
    }

    /// <summary>The battery's level as a number, in place of the icon. The caller disposes it.</summary>
    /// <param name="percent">0 to 100.</param>
    public static Icon CreateBattery(int percent, bool charging, int? size = null)
    {
        using var bmp = DrawBattery(percent, charging, size ?? TraySize());
        // An Icon made from a handle doesn't own it: copy it, and destroy the first one here.
        var handle = bmp.GetHicon();
        try { using var made = Icon.FromHandle(handle); return (Icon)made.Clone(); }
        finally { DestroyIcon(handle); }
    }

    internal const int Low = 15, GettingLow = 30;
    internal static readonly Color LowBack = Color.FromArgb(0xC4, 0x2B, 0x1C), GettingLowBack = Color.FromArgb(0xFF, 0xB8, 0x4D), ChargingBack = Color.FromArgb(0x12, 0x7A, 0x48), UsualBack = Color.FromArgb(0x20, 0x24, 0x2C);

    /// <summary>A filled tile, because the taskbar can be light or dark. While charging the number makes room for a bolt: colour alone doesn't tell everybody.</summary>
    internal static Bitmap DrawBattery(int percent, bool charging, int size)
    {
        percent = Math.Clamp(percent, 0, 100);
        var back = charging ? ChargingBack : percent <= Low ? LowBack : percent <= GettingLow ? GettingLowBack : UsualBack;
        var ink = back == GettingLowBack ? Color.Black : Color.White;
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using (var tile = new GraphicsPath())
        using (var brush = new SolidBrush(back))
        {
            float d = size * 0.36f;
            tile.AddArc(new RectangleF(0, 0, d, d), 180, 90); tile.AddArc(new RectangleF(size - d, 0, d, d), 270, 90);
            tile.AddArc(new RectangleF(size - d, size - d, d, d), 0, 90); tile.AddArc(new RectangleF(0, size - d, d, d), 90, 90);
            tile.CloseFigure();
            g.FillPath(brush, tile);
        }
        using var pen = new SolidBrush(ink);
        float margin = MathF.Max(1, MathF.Round(size / 16f)), top = MathF.Round(size * 0.19f), bottom = size - top, bolt = 0;
        if (charging)
        {
            bolt = MathF.Round(size * 0.31f);
            top = margin; bottom = size - bolt - margin;
            // Lying below the number: as wide as the tile allows, since next to it nothing would be left of either.
            float y = size - bolt, h = bolt - margin * 0.5f, x = size / 2f;
            g.FillPolygon(pen, (PointF[])[new(x + size * 0.06f, y), new(x - size * 0.31f, y + h * 0.62f), new(x - size * 0.02f, y + h * 0.62f), new(x - size * 0.06f, y + h), new(x + size * 0.31f, y + h * 0.38f), new(x + size * 0.02f, y + h * 0.38f)]);
        }
        using var text = new GraphicsPath();
        using (var family = Digits()) text.AddString(percent.ToString(CultureInfo.InvariantCulture), family, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        // Stretched to the same height for every number, and never wider than the tile.
        var b = text.GetBounds();
        float height = bottom - top, wide = Math.Min(size - 2 * margin, b.Width * height / b.Height);
        using var fit = new Matrix();
        fit.Translate((size - wide) / 2, top);
        fit.Scale(wide / b.Width, height / b.Height);
        fit.Translate(-b.X, -b.Y);
        text.Transform(fit);
        g.FillPath(pen, text);
        return bmp;
    }

    private static FontFamily Digits()
    {
        try { return new FontFamily("Segoe UI"); }
        catch (ArgumentException) { return new FontFamily(GenericFontFamilies.SansSerif); }
    }

    /// <summary>Pixels of a small icon on the screen the taskbar is on, now: its scale can change while BaseDeck runs.</summary>
    public static int TraySize()
    {
        try
        {
            var bar = FindWindow("Shell_TrayWnd", null);
            uint dpi = bar == IntPtr.Zero ? 0 : GetDpiForWindow(bar);
            if (dpi > 0 && GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi) is > 0 and var size) return Math.Clamp(size, 16, 128);
        }
        catch (EntryPointNotFoundException) { }
        return Math.Clamp(System.Windows.Forms.SystemInformation.SmallIconSize.Width, 16, 128);
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string name, string? title);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    /// <summary>The icon frame closest to (at least) the given pixel size, for in-window images.</summary>
    public static System.Windows.Media.ImageSource Image(int pixels)
    {
        using var s = Open();
        var dec = new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = dec.Frames.OrderBy(f => f.PixelWidth).FirstOrDefault(f => f.PixelWidth >= pixels) ?? dec.Frames.Last();
        frame.Freeze();
        return frame;
    }

    /// <summary>Window/taskbar icon; WPF picks the best frame for each size.</summary>
    public static System.Windows.Media.ImageSource WindowIcon
    {
        get
        {
            using var s = Open();
            var frame = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
    }
}

/// <summary>
/// What the tray shows: the battery's level, or the standard icon when there is none. Draws only when something changes, and lets go
/// of each icon as soon as the next one is in its place, so a session of weeks holds exactly one.
/// </summary>
/// <param name="show">Puts an icon into the tray. Windows makes its own copy of it there.</param>
internal sealed class TrayBatteryIcon(Action<Icon?> show, Func<int>? size = null) : IDisposable
{
    private readonly Func<int> _size = size ?? TrayIcon.TraySize;
    private Icon? _now;
    private (int? Percent, bool Charging, int Size)? _shown;
    private bool _disposed;

    public (int? Percent, bool Charging, int Size)? Shown => _shown;

    /// <param name="percent">Null for the standard icon.</param>
    public void Show(int? percent, bool charging)
    {
        if (_disposed) return;
        var wanted = (percent, percent != null && charging, _size());
        if (wanted == _shown) return;
        Icon next;
        try { next = percent is int p ? TrayIcon.CreateBattery(p, charging, wanted.Item3) : TrayIcon.Create(wanted.Item3); }
        catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException && _now != null) { App.Log(e); return; } // no drawing just now: the old one stays
        show(next);
        _now?.Dispose();
        (_now, _shown) = (next, wanted);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        show(null);
        _now?.Dispose();
        (_now, _shown) = (null, null);
    }
}

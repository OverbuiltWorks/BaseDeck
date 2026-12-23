using System.IO;
using System.Drawing;
using System.Windows.Media.Imaging;

namespace BaseDeck.UI;

/// <summary>The app icon (Assets/BaseDeck.ico, also the exe's icon) for the tray and the window.</summary>
internal static class TrayIcon
{
    private static Stream Open() =>
        typeof(TrayIcon).Assembly.GetManifestResourceStream("BaseDeck.ico") ?? throw new InvalidOperationException("Icon resource missing.");

    /// <summary>Tray icon at the system's small-icon size for the current DPI.</summary>
    /// <param name="battery">Percent, for a small bar along the bottom; null for the icon as it is.</param>
    public static Icon Create(int? battery = null)
    {
        using var s = Open();
        var icon = new Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
        if (battery is not int percent) return icon;
        using (icon)
        using (var bmp = DrawBattery(icon, percent))
        {
            var handle = bmp.GetHicon();
            try { using var made = Icon.FromHandle(handle); return (Icon)made.Clone(); }
            finally { DestroyIcon(handle); }
        }
    }

    internal static Bitmap DrawBattery(Icon icon, int percent)
    {
        var bmp = icon.ToBitmap();
        using var g = Graphics.FromImage(bmp);
        int h = Math.Max(4, bmp.Height / 4), w = bmp.Width;
        // Dark frame and light bar: readable on a light and on a dark taskbar.
        g.FillRectangle(Brushes.Black, 0, bmp.Height - h, w, h);
        using var fill = new SolidBrush(percent <= 15 ? Color.FromArgb(255, 107, 107) : percent <= 30 ? Color.FromArgb(255, 184, 77) : Color.FromArgb(87, 217, 143));
        g.FillRectangle(fill, 1, bmp.Height - h + 1, Math.Max(1, (int)Math.Round((w - 2) * Math.Clamp(percent, 0, 100) / 100.0)), h - 2);
        return bmp;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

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

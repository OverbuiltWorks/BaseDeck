using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace BaseDeck.UI;

/// <summary>
/// The app's colours: its own dark ones, or Windows' while a contrast theme is on. Everything refers to them with
/// DynamicResource (in code: <see cref="Use"/>), so a change shows at once.
/// </summary>
internal static class Theme
{
    private static bool _watching;
    /// <summary>For tests and screenshots: a contrast theme with these colours, whatever Windows uses.</summary>
    private static ContrastColors? _forced;

    /// <summary>The colours were swapped (UI thread): for things that draw themselves.</summary>
    public static event Action? Changed;
    public static bool HighContrast { get; private set; }

    internal readonly record struct ContrastColors(Color Window, Color Text, Color Highlight, Color HighlightText, Color Button, Color ButtonText, Color Disabled, Color Link);

    private static ContrastColors FromWindows() => new(SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor,
        SystemColors.ControlColor, SystemColors.ControlTextColor, SystemColors.GrayTextColor, SystemColors.HotTrackColor);

    public static void Start()
    {
        Apply();
        if (_watching) return;
        _watching = true;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color or UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
    }

    internal static void Force(ContrastColors? colors) { _forced = colors; Apply(); }

    private static ContrastColors? _applied;

    private static void Apply()
    {
        if (Application.Current is not { } app) return;
        ContrastColors? now = _forced ?? (SystemParameters.HighContrast ? FromWindows() : null);
        if (now == _applied) return;
        _applied = now;
        HighContrast = now != null;
        app.Resources.MergedDictionaries[0] = now is { } c ? Contrast(c) : new ResourceDictionary { Source = new Uri("/BaseDeck;component/Themes/Dark.xaml", UriKind.Relative) };
        Changed?.Invoke();
    }

    /// <summary>Only the pairs of colours Windows guarantees to be readable: text on window, on button, on highlight.</summary>
    internal static ResourceDictionary Contrast(ContrastColors c)
    {
        var d = new ResourceDictionary();
        void Set(Color color, params string[] keys) { foreach (var k in keys) { var b = new SolidColorBrush(color); b.Freeze(); d[k] = b; } }
        Set(c.Window, "Bg", "Panel", "PanelHi", "Tip", "Fly", "FlyFoot", "Osd", "Inset", "GraphBg", "Knob", "FlyKnob");
        Set(c.Button, "Subtle");
        Set(c.ButtonText, "Line");
        Set(c.Text, "Fg", "Dim", "TipLine", "Edge", "BoxEdge", "Track", "FlyTrack", "FlyKnobEdge", "Scroll", "InsetLine", "GraphText", "GraphZero", "Good", "Warn", "Bad", "Star");
        Set(c.Highlight, "Accent", "AccentDim", "AccentFill");
        Set(c.HighlightText, "OnAccent");
        Set(c.Disabled, "Disabled", "GraphGrid");
        Set(c.Link, "Link");
        Set(Colors.Transparent, "Hover", "Press", "GraphFill");
        return d;
    }

    /// <summary>Windows draws a light title bar unless it is asked for a dark one. Falls back to Win10 1903/1909 attribute 19.</summary>
    public static void ShowTitleBar(this Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd != IntPtr.Zero) ApplyDarkTitleBar(hwnd, !HighContrast);
    }

    internal static int ApplyDarkTitleBar(IntPtr hwnd, bool dark, Func<IntPtr, int, int, int>? setter = null)
    {
        int value = dark ? 1 : 0;
        setter ??= (h, attr, v) => DwmSetWindowAttribute(h, attr, ref v, sizeof(int));
        int hr = setter(hwnd, 20, value); // DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 2004+ / Win11)
        return hr == 0 ? 0 : setter(hwnd, 19, value); // Win10 1903/1909 fallback
    }

    /// <summary>For a dialog: the title bar in the app's colours from the start.</summary>
    public static void OwnTitleBar(this Window w) => w.SourceInitialized += (_, _) => w.ShowTitleBar();

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Set a property to a theme colour, now and after every change of theme.</summary>
    public static void Use(this FrameworkElement e, DependencyProperty property, string key) => e.SetResourceReference(property, key);
}

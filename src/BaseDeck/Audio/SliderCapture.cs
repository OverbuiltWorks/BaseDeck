using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace BaseDeck.Audio;

/// <summary>
/// Finds out what volume the user asked for when Windows can't hold it. Any Windows volume UI
/// (taskbar flyout, Quick Settings, Settings, third-party mixers) calls the endpoint's
/// SetMasterVolume, which fires a notification but snaps back to 100%. When that happens we read
/// the slider the user is dragging (under the cursor, or focused for keyboard use) through UI
/// Automation. Also keeps the screen rectangles of the taskbar's volume icon, for wheel scrolling.
/// Runs on its own thread: UI Automation calls must never block the UI thread or the input hooks.
/// </summary>
internal sealed class SliderCapture : IDisposable
{
    private readonly Action<int, bool> _onPercent;
    private readonly Action _onStepDown;
    private readonly SemaphoreSlim _poke = new(0, 1);
    private readonly int _ownPid = Environment.ProcessId;
    private volatile bool _running = true;
    private long _lastTrayScan;

    /// <summary>Screen rectangles (physical pixels) of the taskbar volume icon(s).</summary>
    public volatile RECT[] TrayVolumeRects = [];

    /// <param name="onPercent">Percent, and whether the slider certainly is a Windows volume control.</param>
    /// <param name="onStepDown">A Windows volume slider was moved down with the keyboard.</param>
    public SliderCapture(Action<int, bool> onPercent, Action onStepDown)
    {
        _onPercent = onPercent;
        _onStepDown = onStepDown;
        var t = new Thread(Loop) { IsBackground = true, Name = "SliderCapture" };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    /// <summary>What the user is moving the slider with, noted when Windows reports the change: a quick key press is over soon after.</summary>
    private enum Gesture { None, Pointer, Touch, KeyDown, KeyUp }
    /// <summary>With the pointer's place at that moment: by the time the slider is read, the pointer may be anywhere.</summary>
    private sealed record Moment(Gesture Gesture, POINT At);
    private Moment? _moment;

    /// <summary>Windows reported a volume change attempt: read the requested value.</summary>
    public void Poke()
    {
        var g = CurrentGesture();
        if (g == Gesture.None || !GetCursorPos(out var at)) return;
        Interlocked.Exchange(ref _moment, new Moment(g, at));
        Wake();
    }

    private void Wake() { try { _poke.Release(); } catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException) { } }

    /// <summary>Rescan the taskbar icon soon (e.g. a wheel event landed on the taskbar but missed).</summary>
    public void RequestTrayScan() { Interlocked.Exchange(ref _lastTrayScan, 0); Wake(); }

    private static Gesture CurrentGesture()
    {
        static bool Held(params int[] keys) => keys.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0);
        // The physical button: the right one for people who have swapped them.
        if (Held(GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON)) return Gesture.Pointer;
        if (Held(VK_DOWN, VK_NEXT, VK_HOME, RightToLeft ? VK_RIGHT : VK_LEFT)) return Gesture.KeyDown;
        if (Held(VK_UP, VK_PRIOR, VK_END, RightToLeft ? VK_LEFT : VK_RIGHT)) return Gesture.KeyUp;
        // Windows hides the pointer while touch or a pen is used.
        var info = new CURSORINFO { Size = Marshal.SizeOf<CURSORINFO>() };
        return GetCursorInfo(ref info) && info.Flags == CURSOR_SUPPRESSED ? Gesture.Touch : Gesture.None;
    }

    /// <summary>Windows' own sliders are mirrored when its display language is written from right to left.</summary>
    private static bool RightToLeft => System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;

    private void Loop()
    {
        try
        {
            try { ScanTray(); } catch (Exception e) { App.Log(e); }
            while (_running)
            {
                bool poked = _poke.Wait(10_000);
                if (!_running) break;
                try
                {
                    if (poked) ReadRequest();
                    if (Environment.TickCount64 - Interlocked.Read(ref _lastTrayScan) > 10_000) ScanTray();
                }
                catch (Exception e) { App.Log(e); }
            }
        }
        finally { _poke.Dispose(); }
    }

    private void ReadRequest()
    {
        if (Interlocked.Exchange(ref _moment, null) is not { } moment) return;
        switch (moment.Gesture)
        {
            case Gesture.Pointer:
                var at = new System.Windows.Point(moment.At.X, moment.At.Y);
                // The slider being dragged or clicked. The one with the focus first: Windows 11 can name the window behind
                // the volume panel as what is under the pointer. In the panel, the pointer on it says it is the volume,
                // whatever it is called in that language.
                var panel = FindSlider(AutomationElement.FocusedElement, focused: true);
                if (panel is { } p && Over(p.Bounds, at))
                    _onPercent(Plausible(p.Percent, p.Bounds, at, mirrored: RightToLeft), true);
                else if (FindSlider(AutomationElement.FromPoint(at), focused: false) is { } s)
                    _onPercent(Plausible(s.Percent, s.Bounds, at, mirrored: s.Trusted && RightToLeft), s.Trusted);
                // While dragging, the pointer may leave it; it keeps the focus. But the pointer may also be busy
                // elsewhere, so this may only rise a little at a time.
                else if (panel is { Named: true } f)
                    _onPercent(Plausible(f.Percent, f.Bounds, at, mirrored: RightToLeft), false);
                break;
            // There is no pointer to check the value against, so it may only rise a little at a time.
            case Gesture.Touch:
                if (FindSlider(AutomationElement.FocusedElement, focused: true) is { Named: true, Percent: < 100 and var t }) _onPercent(t, false);
                break;
            // Windows' slider always starts from the 100 % it snaps back to, so its value says nothing about how loud
            // the user wants it, only that it was moved down.
            case Gesture.KeyDown:
                if (FindSlider(AutomationElement.FocusedElement, focused: true) is { Named: true, Percent: < 100 }) _onStepDown();
                break;
        }
    }

    /// <summary>The pointer is on the slider, or just beside it: people aren't exact while they drag.</summary>
    internal static bool Over(System.Windows.Rect slider, System.Windows.Point pointer)
    {
        if (slider.IsEmpty) return false;
        slider.Inflate(24, 24);
        return slider.Contains(pointer);
    }

    /// <summary>
    /// The slider may already have snapped back to 100 % when it is read. The pointer tells: where the two
    /// disagree, take the lower.
    /// </summary>
    /// <param name="mirrored">The slider's low end is on the right.</param>
    internal static int Plausible(int percent, System.Windows.Rect slider, System.Windows.Point pointer, bool mirrored = false)
    {
        if (slider.IsEmpty || slider.Width < 1 || slider.Height < 1) return percent;
        double at = slider.Width >= slider.Height ? (mirrored ? slider.Right - pointer.X : pointer.X - slider.Left) / slider.Width : (slider.Bottom - pointer.Y) / slider.Height;
        int pointed = (int)Math.Round(Math.Clamp(at, 0, 1) * 100);
        if (percent == 100 && pointed < 97) return pointed; // snapped back
        return Math.Abs(pointed - percent) <= 10 ? percent : Math.Min(pointed, percent);
    }

    /// <summary>
    /// Any slider can be under the pointer when Windows reports a change: a video's seek bar, a web page's own
    /// volume. Sliders of Windows' own volume panels are trusted; the bridge limits how far others can raise the volume.
    /// A focused slider only counts in a volume panel: focus can rest on a web page's slider for hours.
    /// </summary>
    private (int Percent, bool Trusted, bool Named, System.Windows.Rect Bounds)? FindSlider(AutomationElement? el, bool focused)
    {
        var walker = TreeWalker.ControlViewWalker;
        for (int i = 0; el != null && i < 4; i++, el = walker.GetParent(el))
        {
            var c = el.Current;
            if (c.ControlType != ControlType.Slider) continue;
            if (c.ProcessId == _ownPid) return null;
            bool trusted = IsWindowsVolumePanel(c.ProcessId);
            if (focused && !trusted) return null;
            string name = c.Name + " " + c.AutomationId;
            bool named = name.Contains("olume", StringComparison.OrdinalIgnoreCase) || name.Contains("Sound output", StringComparison.OrdinalIgnoreCase);
            if (!el.TryGetCurrentPattern(RangeValuePattern.Pattern, out var o)) return null;
            var rv = ((RangeValuePattern)o).Current;
            if (rv.Maximum <= rv.Minimum) return null;
            return ((int)Math.Round(Math.Clamp((rv.Value - rv.Minimum) / (rv.Maximum - rv.Minimum), 0, 1) * 100), trusted, named, c.BoundingRectangle);
        }
        return null;
    }

    private static readonly HashSet<string> VolumePanels = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "ShellHost", "SystemSettings", "SndVol", "EarTrumpet",
    };

    private static bool IsWindowsVolumePanel(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return VolumePanels.Contains(p.ProcessName); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    private static bool IsVolumeName(string n) =>
        n.Contains("Arctis", StringComparison.OrdinalIgnoreCase) || n.Contains("Volume", StringComparison.OrdinalIgnoreCase) ||
        n.StartsWith("Speakers", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Headphones", StringComparison.OrdinalIgnoreCase);

    private void ScanTray()
    {
        Interlocked.Exchange(ref _lastTrayScan, Environment.TickCount64);
        var rects = new List<RECT>();
        var buttons = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        var trayCond = new PropertyCondition(AutomationElement.ClassNameProperty, "TrayNotifyWnd");
        var quickSettings = new AndCondition(buttons, new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "ControlCenterButton"),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.OmniButton"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NormalButton")));

        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            AutomationElementCollection bars;
            try { bars = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, cls)); }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { continue; }

            foreach (AutomationElement bar in bars)
            {
                try
                {
                    int before = rects.Count;
                    var tray = bar.FindFirst(TreeScope.Children, trayCond);
                    if (tray != null) CollectVolumeButtons(tray.FindAll(TreeScope.Descendants, buttons), rects);
                    if (rects.Count == before) CollectVolumeButtons(bar.FindAll(TreeScope.Descendants, quickSettings), rects);
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { }
            }
        }
        if (rects.Count > 0) TrayVolumeRects = rects.ToArray(); // a scan can come back empty mid-redraw: keep the last good one
    }

    private static void CollectVolumeButtons(AutomationElementCollection items, List<RECT> rects)
    {
        foreach (AutomationElement b in items)
        {
            try
            {
                var c = b.Current;
                if (c.AutomationId != "NotifyItemIcon" && IsVolumeName(c.Name ?? "")) // not another volume app's icon
                {
                    var r = c.BoundingRectangle;
                    if (!r.IsEmpty) rects.Add(new RECT { Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom });
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { }
        }
    }

    public bool IsOverTrayVolume(int x, int y)
    {
        foreach (var r in TrayVolumeRects)
            if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return IsTaskbarAt(x, y);
        return false;
    }

    /// <summary>The icon's place on screen can be covered by a full-screen video or a hidden taskbar's neighbour.</summary>
    private static bool IsTaskbarAt(int x, int y)
    {
        var root = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), GA_ROOT);
        var name = new System.Text.StringBuilder(64);
        return GetClassNameW(root, name, name.Capacity) > 0 && name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    public void Dispose() { _running = false; Wake(); }

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT At; }
    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_END = 0x23, VK_HOME = 0x24,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
    private const int SM_SWAPBUTTON = 23, CURSOR_SUPPRESSED = 2;
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    private const uint GA_ROOT = 2;
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
}

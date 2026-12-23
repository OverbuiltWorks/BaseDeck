using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BaseDeck.Games;

/// <summary>
/// Windows' own answers. Nothing is put into other programs: Windows sends a message when another window comes to the
/// front, and processes are opened with the right to ask for their name only (PROCESS_QUERY_LIMITED_INFORMATION), which
/// also works for programs that run as administrator and for protected ones.
/// </summary>
internal sealed class WindowsPrograms : IPrograms
{
    private IntPtr _hook, _restored;
    private WinEventProc? _proc; // must outlive the hook
    private DispatcherTimer? _poll;
    private IntPtr _polled;

    public event Action? FrontChanged;

    public void Watch(bool on)
    {
        if (on == (_hook != IntPtr.Zero || _restored != IntPtr.Zero || _poll != null)) return;
        if (!on)
        {
            foreach (var hook in new[] { _hook, _restored }) if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            _hook = _restored = IntPtr.Zero;
            _poll?.Stop();
            _poll = null;
            return;
        }
        // BaseDeck's own windows are reported too (no WINEVENT_SKIPOWNPROCESS): a game can close while they are in front.
        _proc ??= (_, _, _, _, _, _, _) => FrontChanged?.Invoke();
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        // A minimized window that is restored isn't reported as coming to the front, and full-screen games minimize themselves on Alt+Tab.
        _restored = SetWinEventHook(EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        if (_hook != IntPtr.Zero && _restored != IntPtr.Zero) return;
        App.Log("Windows doesn't report which window is in front, so BaseDeck looks every two seconds.");
        _poll = new() { Interval = TimeSpan.FromSeconds(2) };
        _poll.Tick += (_, _) => { if (GetForegroundWindow() is var w && w != _polled) { _polled = w; FrontChanged?.Invoke(); } };
        _poll.Start();
    }

    public RunningProgram? InFront() => GetForegroundWindow() is var w && w != IntPtr.Zero ? Of(w) : null;

    private static RunningProgram? Of(IntPtr window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0) return null;
        if (pid == Environment.ProcessId) return new((int)pid, "BaseDeck.exe") { Own = true };
        var p = Ask(pid);
        if (p == null || !p.Exe.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return p;
        // The frame around a Store app belongs to Windows; the app is a window inside it.
        uint inside = 0;
        EnumChildWindows(window, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint other);
            if (other == pid || other == 0) return true;
            inside = other;
            return false;
        }, IntPtr.Zero);
        return inside == 0 ? null : Ask(inside);
    }

    private static RunningProgram? Ask(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return NameOf(pid) is { } exe ? new((int)pid, exe) : null;
        try
        {
            var buffer = new char[1024];
            uint size = (uint)buffer.Length;
            if (!QueryFullProcessImageNameW(h, 0, buffer, ref size))
            {
                buffer = new char[32768]; // the longest path there is
                size = (uint)buffer.Length;
                if (!QueryFullProcessImageNameW(h, 0, buffer, ref size)) return NameOf(pid) is { } name ? new((int)pid, name) : null;
            }
            string path = new(buffer, 0, (int)size);
            uint length = (uint)buffer.Length;
            string? package = GetPackageFamilyName(h, ref length, buffer) == 0 && length > 1 ? new(buffer, 0, (int)length - 1) : GameMatch.FamilyOf(path);
            GetProcessTimes(h, out long started, out _, out _, out _);
            return new((int)pid, Path.GetFileName(path), path, package, Started: started);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>For a process that can't be opened at all: the list of processes has at least the name of its file.</summary>
    private static string? NameOf(uint pid)
    {
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE) return null;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool more = Process32FirstW(snapshot, ref e); more; more = Process32NextW(snapshot, ref e))
                if (e.th32ProcessID == pid) return e.szExeFile;
            return null;
        }
        finally { CloseHandle(snapshot); }
    }

    public bool IsRunning(RunningProgram p)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Pid);
        if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED; // there, but not to be asked
        try
        {
            // The number may belong to another process by now.
            return GetExitCodeProcess(h, out uint code) && code == STILL_ACTIVE && (p.Started == 0 || !GetProcessTimes(h, out long started, out _, out _, out _) || started == p.Started);
        }
        finally { CloseHandle(h); }
    }

    private static readonly HashSet<string> Shell = new(StringComparer.OrdinalIgnoreCase)
        { "explorer.exe", "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "LockApp.exe", "SystemSettings.exe" };

    public IReadOnlyList<RunningProgram> WithWindows()
    {
        var found = new List<RunningProgram>();
        // From the top down, which is the order they were last used in.
        EnumWindows((w, _) =>
        {
            if (!IsWindowVisible(w)) return true;
            int style = GetWindowLongW(w, GWL_EXSTYLE);
            if ((style & WS_EX_TOOLWINDOW) != 0 || (GetWindow(w, GW_OWNER) != IntPtr.Zero && (style & WS_EX_APPWINDOW) == 0)) return true;
            if (DwmGetWindowAttribute(w, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true; // on another desktop, or a sleeping app
            var text = new char[256];
            int n = GetWindowTextW(w, text, text.Length);
            if (n == 0 || Of(w) is not { Own: false, Path: { } path } p || Shell.Contains(p.Exe)) return true;
            if (!found.Any(f => path.Equals(f.Path, StringComparison.OrdinalIgnoreCase))) found.Add(p with { Title = new(text, 0, n) });
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public ImageSource? Icon(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, default, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or ExternalException) { return null; } // the first letter is shown instead
    }

    public void Dispose() => Watch(false);

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZEEND = 0x0017, WINEVENT_OUTOFCONTEXT = 0, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, STILL_ACTIVE = 259, TH32CS_SNAPPROCESS = 2, GW_OWNER = 4;
    private const int ERROR_ACCESS_DENIED = 5, GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, DWMWA_CLOAKED = 14;
    private static readonly IntPtr INVALID_HANDLE_VALUE = -1;

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc proc, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, [Out] char[] text, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, [Out] char[] name, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr h, ref uint length, [Out] char[] name);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long ended, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W e);
}

using System.Runtime.InteropServices;

namespace BaseDeck.Audio;

/// <summary>
/// Volume keys, the wheel over the taskbar's speaker icon, and Windows' volume sliders.
/// Low-level hooks live on their own thread with its own message loop: Windows silently removes
/// a hook whose thread is too busy to answer, and the UI thread can be busy (startup, EQ fitting).
/// </summary>
internal sealed class WindowsVolumeInput : IVolumeInput
{
    private readonly Thread _thread;
    private readonly SliderCapture _capture;
    private readonly object _lock = new();
    private IntPtr _keyHook, _mouseHook;
    private HookProc? _keyProc, _mouseProc;
    private volatile uint _threadId;
    private volatile bool _disposed;
    private int _wheelAccum;
    private int _heldKey;
    private long _lastWheelTick;

    public Func<bool> Active { get; set; } = () => false;
    public event Action<int>? Stepped;
    public event Action<int, bool>? SliderMoved;

    public WindowsVolumeInput()
    {
        _capture = new SliderCapture((p, trusted) => { if (!_disposed) SliderMoved?.Invoke(p, trusted); },
            () => { if (!_disposed) Stepped?.Invoke(-VolumeBridge.KeyStep); });
        // Windows holds every mouse movement back until the hook has returned. At normal priority that can take a while
        // when a game uses the whole processor; there is hardly anything to do, so going first costs the game nothing.
        _thread = new Thread(Run) { IsBackground = true, Name = "VolumeHooks", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public void Poke() => _capture.Poke();

    public void ActiveChanged()
    {
        if (_threadId is var id and not 0) PostThreadMessageW(id, WM_ACTIVE_CHANGED, IntPtr.Zero, IntPtr.Zero);
    }

    private void Run()
    {
        // Force the message queue into being before publishing the thread id, so WM_QUIT can't be lost.
        PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
        lock (_lock)
        {
            if (_disposed) return;
            _threadId = GetCurrentThreadId();
        }
        _keyProc = OnKey;
        _mouseProc = OnMouse;
        SetTimer(IntPtr.Zero, UIntPtr.Zero, 5 * 60_000, IntPtr.Zero);
        if (Active()) Hook();
        while (!_disposed && GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            // Hooks see every key press and mouse move, so they exist only while they are needed. Windows drops a hook
            // it finds too slow without a word, so they are renewed now and then.
            if (msg.message is not (WM_ACTIVE_CHANGED or WM_TIMER)) continue;
            bool active = Active();
            if (active == (_keyHook != IntPtr.Zero) && msg.message == WM_ACTIVE_CHANGED) continue;
            Unhook();
            if (active) Hook();
        }
        Unhook();
    }

    private void Hook()
    {
        _keyHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyProc!, GetModuleHandleW(null), 0);
        if (_keyHook == IntPtr.Zero) App.Log($"Volume keys can't be followed (error {Marshal.GetLastWin32Error()}).");
        _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc!, GetModuleHandleW(null), 0);
        if (_mouseHook == IntPtr.Zero) App.Log($"The mouse wheel can't be followed (error {Marshal.GetLastWin32Error()}).");
    }

    private void Unhook()
    {
        if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        _keyHook = _mouseHook = IntPtr.Zero;
        _heldKey = 0;
    }

    private IntPtr OnKey(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Only volume up/down, and only while the headset's volume is BaseDeck's to set.
        // Mute passes through: Windows' mute does work on the base station.
        if (nCode >= 0 && !_disposed && Marshal.ReadInt32(lParam) is var vk && vk is VK_VOLUME_UP or VK_VOLUME_DOWN && Active())
        {
            if ((int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN)
            {
                // A held key repeats about 30 times a second: go up at half speed, so it can't shoot to full volume.
                Stepped?.Invoke(vk == VK_VOLUME_DOWN ? -VolumeBridge.KeyStep : _heldKey == vk ? VolumeBridge.KeyStep / 2 : VolumeBridge.KeyStep);
                _heldKey = vk;
            }
            else _heldKey = 0;
            return 1; // swallow: Windows would only show a useless 100% flyout
        }
        return CallNextHookEx(_keyHook, nCode, wParam, lParam);
    }

    private IntPtr OnMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Wheel over the taskbar speaker icon: step the headset volume instead of Windows' pinned one.
        if (nCode >= 0 && !_disposed && (int)wParam == WM_MOUSEWHEEL && Active())
        {
            int x = Marshal.ReadInt32(lParam), y = Marshal.ReadInt32(lParam, 4);
            if (_capture.IsOverTrayVolume(x, y))
            {
                int delta = (short)(Marshal.ReadInt32(lParam, 8) >> 16);
                long now = Environment.TickCount64;
                if (now - _lastWheelTick > 500 || (_wheelAccum > 0 && delta < 0) || (_wheelAccum < 0 && delta > 0))
                    _wheelAccum = 0;
                _lastWheelTick = now;
                _wheelAccum += delta;
                int notches = _wheelAccum / 120;
                _wheelAccum %= 120;
                if (notches != 0) Stepped?.Invoke(notches * VolumeBridge.KeyStep);
                return 1;
            }
            _wheelAccum = 0;
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        uint tid;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            tid = _threadId;
        }
        if (tid != 0) PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(500);
        _capture.Dispose();
    }

    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    private const int VK_VOLUME_DOWN = 0xAE, VK_VOLUME_UP = 0xAF;
    private const int WH_MOUSE_LL = 14, WM_MOUSEWHEEL = 0x20A;
    private const uint PM_NOREMOVE = 0x0000, WM_QUIT = 0x0012, WM_TIMER = 0x0113, WM_ACTIVE_CHANGED = 0x8001;
    [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint ms, IntPtr proc);
    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}

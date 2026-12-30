using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace BaseDeck.Input;

/// <summary>Where hotkeys are registered. The tests have a simulated one.</summary>
internal interface IHotkeyHost : IDisposable
{
    /// <summary>False when another program, or another id, already has these keys.</summary>
    /// <param name="repeats">Holding the keys down presses them again and again.</param>
    bool Register(int id, Hotkey keys, bool repeats);
    void Unregister(int id);
    /// <summary>On the thread that made this.</summary>
    event Action<int>? Pressed;
}

/// <summary>
/// Windows' own hotkeys (RegisterHotKey): it says when exactly these keys are pressed, and nothing about any others, so this isn't a
/// keyboard hook. They belong to a window without a face, made with the first one. Use it from one thread.
/// </summary>
internal sealed class WindowsHotkeys : IHotkeyHost
{
    private const int WM_HOTKEY = 0x0312, ERROR_HOTKEY_ALREADY_REGISTERED = 1409;
    private const uint MOD_NOREPEAT = 0x4000;
    private static readonly IntPtr MessageOnly = -3;

    private readonly HashSet<int> _ids = new();
    private HwndSource? _window;

    public event Action<int>? Pressed;
    /// <summary>For the tests.</summary>
    internal IntPtr Handle => _window?.Handle ?? IntPtr.Zero;

    public bool Register(int id, Hotkey keys, bool repeats)
    {
        if (_window == null)
        {
            _window = new HwndSource(new HwndSourceParameters("BaseDeck hotkeys", 0, 0) { ParentWindow = MessageOnly, WindowStyle = 0 });
            _window.AddHook(OnMessage);
        }
        Unregister(id);
        if (RegisterHotKey(_window.Handle, id, (uint)keys.Modifiers | (repeats ? 0 : MOD_NOREPEAT), (uint)keys.Key)) { _ids.Add(id); return true; }
        int error = Marshal.GetLastWin32Error();
        if (error != ERROR_HOTKEY_ALREADY_REGISTERED) App.Log($"The hotkey {keys} couldn't be registered (error {error}).");
        return false;
    }

    public void Unregister(int id)
    {
        if (_ids.Remove(id) && _window != null) UnregisterHotKey(_window.Handle, id);
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr id, IntPtr keys, ref bool handled)
    {
        // One that was pressed just before it was given up can still be waiting.
        if (message != WM_HOTKEY || !_ids.Contains((int)id)) return IntPtr.Zero;
        handled = true;
        Pressed?.Invoke((int)id);
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (int id in _ids.ToList()) Unregister(id);
        _window?.RemoveHook(OnMessage);
        _window?.Dispose();
        _window = null;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr window, int id);
}

/// <summary>For the tests: remembers what is registered, and presses it.</summary>
internal sealed class SimulatedHotkeys : IHotkeyHost
{
    public Dictionary<int, Hotkey> Registered { get; } = new();
    /// <summary>What other programs have.</summary>
    public HashSet<Hotkey> Taken { get; } = new();
    public bool Disposed { get; private set; }
    public event Action<int>? Pressed;

    public bool Register(int id, Hotkey keys, bool repeats)
    {
        Unregister(id);
        return !Taken.Contains(keys) && !Registered.ContainsValue(keys) && Registered.TryAdd(id, keys);
    }

    public void Unregister(int id) => Registered.Remove(id);

    /// <returns>False if nothing here has these keys: then another program gets them.</returns>
    public bool Press(Hotkey keys)
    {
        foreach (var (id, k) in Registered.ToList()) if (k == keys) { Pressed?.Invoke(id); return true; }
        return false;
    }

    public void Dispose() { Registered.Clear(); Disposed = true; }
}

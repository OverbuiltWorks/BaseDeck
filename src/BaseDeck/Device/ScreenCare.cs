using System.IO;
using System.Runtime.InteropServices;

namespace BaseDeck.Device;

/// <summary>
/// When the base station's screen goes dark and when it comes back. It is an OLED: what glows all day burns in, and it
/// glows all night because USB keeps its power. Only decides; whoever asks does the sending and says how it went.
/// </summary>
internal sealed class ScreenCare
{
    /// <summary>Minutes without anyone there; 0 is never.</summary>
    public static readonly int[] Choices = [0, 5, 10, 30];

    /// <summary>With Windows locked nobody is there. A moment is left to type the PIN, or to see the volume after turning the dial.</summary>
    public static readonly TimeSpan WhenLocked = TimeSpan.FromSeconds(10);
    /// <summary>How often to look for someone coming back. Only while it is dark: Windows doesn't tell, short of a keyboard hook.</summary>
    public static readonly TimeSpan Watch = TimeSpan.FromMilliseconds(500);
    /// <summary>The pause after the base station didn't take "show your own screen".</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);

    public enum Step { None, GoDark, GiveBack }
    private enum Screen { Own, Dark, Unknown }

    private Screen _screen = Screen.Own;
    private DateTime? _touched;  // someone used the headset or the base station
    private DateTime? _retryAt;
    private DateTime? _refusedAt; // it wouldn't go dark: not again until someone has been there

    /// <summary>Null: never.</summary>
    public TimeSpan? After { get; private set; }
    public bool Locked { get; set; }
    /// <summary>The last picture didn't get through.</summary>
    public bool Refused => _refusedAt != null;
    public bool OwnScreen => _screen == Screen.Own;
    public bool Dark => _screen == Screen.Dark;

    /// <summary>The choice closest to what a settings file says, so that what is done is always what is shown.</summary>
    public static int Nearest(int minutes) => Choices.MinBy(c => Math.Abs((long)c - minutes));

    public void SetMinutes(int minutes) => After = minutes > 0 ? TimeSpan.FromMinutes(minutes) : null;

    /// <summary>A base station was connected. If a picture may have been left on it, that has to be settled first.</summary>
    public void Connected(bool leftDark)
    {
        _screen = leftDark ? Screen.Unknown : Screen.Own;
        _refusedAt = null;
        _retryAt = null;
    }

    /// <summary>The dial, a button or the menu was used, or the headset was switched on.</summary>
    public void Touched(DateTime now) => _touched = now;

    /// <summary>The base station has probably drawn something itself, like a new battery level.</summary>
    public void MayHaveRedrawn() { if (_screen == Screen.Dark) _screen = Screen.Unknown; }

    private TimeSpan Idle(DateTime now, TimeSpan pcIdle) => _touched is { } t && now - t < pcIdle ? now - t : pcIdle;

    private bool Away(DateTime now, TimeSpan pcIdle, bool gg) => After is { } limit && !gg && Idle(now, pcIdle) >= (Locked ? WhenLocked : limit);

    /// <param name="now">A clock that goes on evenly.</param>
    /// <param name="pcIdle">Since the last key or mouse movement.</param>
    /// <param name="gg">SteelSeries GG is running: it draws on the screen too, so it is left alone.</param>
    public Step Look(DateTime now, TimeSpan pcIdle, bool gg)
    {
        bool away = Away(now, pcIdle, gg);
        if (!away || now - Idle(now, pcIdle) > _refusedAt) _refusedAt = null;
        if (away && _refusedAt == null) return _screen == Screen.Dark ? Step.None : Step.GoDark;
        return _screen == Screen.Own || now < _retryAt ? Step.None : Step.GiveBack;
    }

    public void Done(Step step)
    {
        _screen = step == Step.GoDark ? Screen.Dark : Screen.Own;
        _retryAt = null;
    }

    public void Failed(Step step, DateTime now)
    {
        _screen = Screen.Unknown; // half of it may be black
        if (step == Step.GoDark) _refusedAt = now; else _retryAt = now + Retry;
    }

    /// <summary>When to look again; null when nothing will change by time alone.</summary>
    public TimeSpan? NextLook(DateTime now, TimeSpan pcIdle, bool gg)
    {
        if (_screen != Screen.Own) return _retryAt > now ? _retryAt - now : Watch;
        if (After is not { } limit || gg) return null;
        if (_refusedAt != null) return limit; // nobody says when someone has been there, and it can't be due before
        var left = (Locked ? WhenLocked : limit) - Idle(now, pcIdle);
        return left > Watch ? left : Watch;
    }

    /// <summary>What is held on a controller is gone a moment later, so with one connected look often: also a short press has to wake the screen.</summary>
    public TimeSpan Soon(TimeSpan next, bool controller)
    {
        if (!controller || Locked) return next;
        var often = TimeSpan.FromMilliseconds(Dark ? 50 : 1000);
        return next < often ? next : often;
    }

    // ---- A note for the next start -------------------------------------------------------------

    private static string NotePath => Path.Combine(AppEnv.DataDir, "screen-is-off");

    /// <summary>The screen may have been left dark: by a crash, a power cut, or on purpose when the PC was shut down.</summary>
    public static bool LeftDark => File.Exists(NotePath);

    /// <summary>Written before the screen goes dark. Without it nobody would know to turn it on again, so an error stops that.</summary>
    public static void NoteDark() { Directory.CreateDirectory(AppEnv.DataDir); File.WriteAllText(NotePath, "BaseDeck turned the base station's screen off and turns it on again at the next start.\r\n"); }

    /// <summary>If this fails, the next start gives the screen back once more. That does no harm.</summary>
    public static void NoteBack()
    {
        try { File.Delete(NotePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
    }
}

/// <summary>
/// Whether somebody plays with a game controller, which Windows doesn't count as input. Only looks, and only when asked:
/// a look says whether a controller was used since the one before.
/// </summary>
/// <param name="state">A number that changes when somebody moves or presses something on the controller in a slot; null when it is empty.</param>
internal sealed class GameControllers(Func<int, uint?> state)
{
    public const int Slots = 4;
    /// <summary>Asking an empty slot is slow, because Windows then searches for new devices.</summary>
    public static readonly TimeSpan EmptyAgain = TimeSpan.FromSeconds(5);

    private readonly (uint? State, DateTime? Asked)[] _slots = new (uint?, DateTime?)[Slots];
    private DateTime? _used;

    /// <summary>One is connected.</summary>
    public bool Any => _slots.Any(s => s.State != null);

    /// <summary>When a controller was last seen to be used; null: not yet.</summary>
    public DateTime? Used(DateTime now)
    {
        for (int i = 0; i < Slots; i++)
        {
            var (before, asked) = _slots[i];
            if (before == null && now - asked < EmptyAgain) continue;
            var found = state(i);
            // The first look only says where it stands. After that, one that was switched on counts too.
            if (found != null && asked != null && found != before) _used = now;
            _slots[i] = (found, now);
        }
        return _used;
    }
}

/// <summary>Xbox controllers, and those that Windows shows as one. Reads only.</summary>
internal static class XInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LeftX, LeftY, RightX, RightY; }

    [DllImport("xinput1_4.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint slot, out XINPUT_STATE state);

    private static bool _missing;

    /// <summary>
    /// What is held, as a number. Not the packet number: that also changes when a stick at rest wavers. So a stick counts
    /// only outside the dead zone Microsoft suggests, in coarse steps, and a trigger only once it is really pressed.
    /// </summary>
    internal static uint Held(ushort buttons, byte leftTrigger, byte rightTrigger, short leftX, short leftY, short rightX, short rightY)
    {
        static uint Axis(short v, int deadZone) => Math.Abs((int)v) <= deadZone ? 0 : (uint)(v >> 12) & 0xF;
        // The two button bits that XInput doesn't use have room for the triggers.
        uint held = buttons & 0xF3FFu | (leftTrigger > 30 ? 0x400u : 0) | (rightTrigger > 30 ? 0x800u : 0);
        return held | Axis(leftX, 7849) << 16 | Axis(leftY, 7849) << 20 | Axis(rightX, 8689) << 24 | Axis(rightY, 8689) << 28;
    }

    public static uint? State(int slot)
    {
        if (_missing) return null;
        try { return XInputGetState((uint)slot, out var s) == 0 ? Held(s.Buttons, s.LeftTrigger, s.RightTrigger, s.LeftX, s.LeftY, s.RightX, s.RightY) : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _missing = true; App.Log(e); return null; }
    }
}

/// <summary>How long nobody has touched this PC's keyboard and mouse, and whether something fills the screen.</summary>
internal static class PcInput
{
    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>Busy (2), a Direct3D program in full screen (3) or a presentation (4).</summary>
    public static bool FullScreen() => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint Size, Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    public static TimeSpan Idle()
    {
        var i = new LASTINPUTINFO { Size = 8 };
        // Both are the low 32 bits of the same counter, so the difference is right even after it has started over.
        if (!GetLastInputInfo(ref i)) return TimeSpan.Zero;
        uint ms = unchecked((uint)Environment.TickCount - i.Tick);
        return ms > int.MaxValue ? TimeSpan.Zero : TimeSpan.FromMilliseconds(ms); // a key pressed at this very moment
    }
}

using System.Runtime.InteropServices;

namespace BaseDeck;

/// <summary>
/// One BaseDeck per Windows user: two would fight over the base station. Starting it again shows the window of the
/// one that is already running, which may be hiding in the tray.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    public enum Result { First, OtherShown, OtherSilent, EarlierRuns }

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show, _quit;
    private RegisteredWaitHandle? _wait, _waitQuit;
    private SingleInstance? _earlier;

    private SingleInstance(Mutex mutex, EventWaitHandle show, EventWaitHandle quit) { _mutex = mutex; _show = show; _quit = quit; }

    /// <param name="askToShow">False for the start at sign-in, which mustn't open a window.</param>
    /// <param name="onShow">Called on a pool thread when someone starts BaseDeck again.</param>
    /// <param name="onQuit">Called on a pool thread when the installer needs the program closed.</param>
    /// <param name="earlier">The name of the app this one replaces: it mustn't be running, and starting it later shows this one.</param>
    public static Result Claim(string name, bool askToShow, Action onShow, Action onQuit, out SingleInstance? held, string? earlier = null)
    {
        held = null;
        EventWaitHandle? show = null;
        Mutex mutex;
        bool nobodyListens, first;
        try
        {
            show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show", out nobodyListens);
            mutex = new Mutex(true, name, out first);
        }
        catch (UnauthorizedAccessException)
        {
            // One that was started as administrator is running and can't be reached from here.
            show?.Dispose();
            return askToShow ? Result.OtherSilent : Result.OtherShown;
        }
        if (first)
        {
            SingleInstance? alsoHeld = null;
            if (earlier != null && Claim(earlier, askToShow: false, onShow, onQuit, out alsoHeld) != Result.First)
            {
                mutex.Dispose();
                show.Dispose();
                return Result.EarlierRuns;
            }
            var me = held = new SingleInstance(mutex, show, new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Quit")) { _earlier = alsoHeld };
            me._waitQuit = ThreadPool.RegisterWaitForSingleObject(me._quit, (_, _) => onQuit(), null, Timeout.Infinite, executeOnlyOnce: true);
            me._wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
            return Result.First;
        }
        mutex.Dispose();
        using (show)
        {
            if (!askToShow) return Result.OtherShown;
            if (nobodyListens) return Result.OtherSilent; // an older version is running
            AllowSetForegroundWindow(-1);
            show.Set();
            return Result.OtherShown;
        }
    }

    public static bool Runs(string name)
    {
        try { if (!Mutex.TryOpenExisting(name, out var m)) return false; m.Dispose(); return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Close the running BaseDeck properly and wait until its process has ended. True if none is running (any more).</summary>
    public static bool AskToQuit(string name, TimeSpan wait)
    {
        if (!Runs(name)) return true;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name + ".Quit", out var quit)) return false; // an older version
            using (quit) quit.Set();
        }
        catch (UnauthorizedAccessException) { return false; } // started as administrator
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < wait; Thread.Sleep(50))
            if (!Runs(name)) return true;
        return false;
    }

    /// <summary>For the tests. The app keeps it until its process ends.</summary>
    public void Dispose()
    {
        _wait?.Unregister(null);
        _waitQuit?.Unregister(null);
        _show.Dispose();
        _quit.Dispose();
        _mutex.Dispose();
        _earlier?.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}

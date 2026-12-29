using System.Diagnostics;
using System.IO;
using System.Windows;

namespace BaseDeck.Install;

/// <summary>`--install` and `--uninstall`, with questions, or without them when `--quiet` is given.</summary>
internal static class SetupCommands
{
    private const string Title = "BaseDeck";

    public static string Version => System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Setup).Assembly)!.InformationalVersion.Split('+')[0];

    /// <summary>Is this the installed copy?</summary>
    public static bool RunsInstalled => string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), SetupPlaces.Real().Target, StringComparison.OrdinalIgnoreCase);

    /// <returns>Exit code: 0 done, 1 failed, 2 cancelled.</returns>
    public static int Install(bool quiet)
    {
        if (StorePackage.Running) return ManagedByWindows(quiet);
        using var only = OnlyOne();
        if (only == null) return AlreadyOpen(quiet);
        var places = SetupPlaces.Current;
        var before = places;
        SetupChoices? choices = null;
        if (!quiet)
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; // or closing the question ends the program
            var ask = new UI.InstallDialog(places, Version);
            if (ask.ShowDialog() != true) return 2;
            choices = ask.Choices;
            places = places with { Programs = choices.Programs };
        }
        bool moves = !string.Equals(before.Target, places.Target, StringComparison.OrdinalIgnoreCase) && before.Registry.Get(before.UninstallKey, "UninstallString") is string;
        // An update that nobody watches (winget) leaves things as they were: without the app, the volume keys do nothing.
        // Not with administrator rights, which the app shouldn't have.
        bool ran = SingleInstance.Runs(AppEnv.InstanceName) || EarlierApp.InstanceName is { } earlier && SingleInstance.Runs(earlier);
        bool startAgain = quiet && ran && !Environment.IsPrivilegedProcess;
        if (!CloseRunning(quiet)) return 1;
        IReadOnlyList<string> missing;
        try { missing = Setup.Install(AppContext.BaseDirectory, places, Version, choices, moves ? before.Exe : null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (startAgain && File.Exists(places.Exe)) Start(places, quiet); // the version from before is still there
            return Failed($"Couldn't install BaseDeck: {e.Message}", e, quiet);
        }
        if (moves)
        {
            try { Setup.RemoveFrom(before); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                App.Log(e);
                if (!quiet) UI.Prompt.Info($"BaseDeck is now installed in {places.Target}, but some files couldn't be removed from {before.Target}: {e.Message}\n\nYou can delete the old folder manually.", Title, warning: true);
            }
        }
        ReplaceEarlier(places, quiet);
        bool launch = ShouldLaunch(quiet, choices, startAgain);
        if (!quiet && (!launch || missing.Count > 0)) UI.Prompt.Info(Installed(missing, places.Exe), Title, warning: missing.Count > 0);
        if (launch) Start(places, quiet);
        return 0;
    }

    /// <summary>What is said at the end.</summary>
    /// <param name="missing">Shortcuts that couldn't be made: then the user has to know where the program is.</param>
    internal static string Installed(IReadOnlyList<string> missing, string exe) => $"BaseDeck {Version} is installed."
        + (missing.Count == 0 ? "" : $"\n\nWindows didn't allow this shortcut: {string.Join(", ", missing)}. You can open BaseDeck from {exe}.");

    internal static bool ShouldLaunch(bool quiet, SetupChoices? choices, bool startAgain) =>
        (!quiet && choices?.Launch == true) || startAgain;

    private static void Start(SetupPlaces places, bool quiet)
    {
        string options = string.Join(" ", new[] { AppEnv.Demo ? "--demo" : "", quiet ? "--minimized" : "" }.Where(o => o != ""));
        try
        {
            using var app = Process.Start(new ProcessStartInfo(places.Exe, options) { UseShellExecute = true });
            // The first start takes some seconds. The setup file shows its window until this process ends.
            if (!quiet) app?.WaitForInputIdle(15000);
        }
        catch (InvalidOperationException) { } // it has ended already
        catch (System.ComponentModel.Win32Exception e)
        {
            App.Log(e);
            if (!quiet) UI.Prompt.Info($"BaseDeck is installed, but Windows couldn't launch it: {e.Message}\n\nOpen it from your Desktop or Start menu shortcut.", Title, warning: true);
        }
    }

    /// <summary>The new program works without this, so trouble here is told but isn't a failed installation.</summary>
    private static void ReplaceEarlier(SetupPlaces places, bool quiet)
    {
        string? message = null;
        try
        {
            if (EarlierApp.Replace(places, asked: !quiet) is { } left) message = $"{EarlierApp.Title} (the earlier version) was removed. Non-BaseDeck files were left in {left}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            message = $"Couldn't remove {EarlierApp.Title} (the earlier version): {e.Message}\n\nUninstall it in Windows Settings > Apps so both versions don't try to control the headset.";
        }
        if (message != null && !quiet) UI.Prompt.Info(message, Title);
    }

    private static int ManagedByWindows(bool quiet)
    {
        if (!quiet) UI.Prompt.Info("This is the Microsoft Store version, which Windows installs and removes. Use Windows Settings > Apps.", Title);
        return 1;
    }

    /// <summary>
    /// Held from before the question until the end: two at once, from a download that was opened twice, delete each other's files.
    /// Null while another one is at it.
    /// </summary>
    internal static Mutex? OnlyOne()
    {
        try
        {
            var mine = new Mutex(false, AppEnv.InstanceName + ".Setup", out bool first);
            if (first) return mine;
            mine.Dispose();
        }
        catch (UnauthorizedAccessException) { } // it was started as administrator
        return null;
    }

    private static int AlreadyOpen(bool quiet)
    {
        const string message = "BaseDeck is already being installed or removed.";
        if (quiet) { App.Log(message); return 1; }
        UI.Prompt.Info(message + " Switch to the existing setup window.", Title);
        return 2;
    }

    public static int Uninstall(bool quiet)
    {
        if (StorePackage.Running) return ManagedByWindows(quiet);
        using var only = OnlyOne();
        if (only == null) return AlreadyOpen(quiet);
        var places = SetupPlaces.Current;
        bool deleteData = false;
        if (!quiet)
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var ask = new UI.UninstallDialog(places);
            if (ask.ShowDialog() != true) return 2;
            deleteData = ask.DeleteData;
        }
        if (!CloseRunning(quiet)) return 1;
        try
        {
            LoadEverything();
            Directory.SetCurrentDirectory(Path.GetTempPath()); // a folder in use can't be removed
            string trash = Setup.TrashFor(places);
            var quieter = PutVolumesBack(places.Data);
            bool cable = !quiet && AppSettings.Load().Voice.Used; // before it is deleted
            var left = Setup.Uninstall(places, trash, deleteData);
            if (!quiet) UI.Prompt.Info(Removed(quieter, cable, left.Count, places.Target), Title);
            DeleteAfterExit(trash); // last: it tries only for some seconds
            // The usual way out runs clean-up code from files that are no longer there. Nothing is left to clean up.
            TerminateProcess(GetCurrentProcess(), 0);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed($"Couldn't remove BaseDeck: {e.Message}\n\nTry again from Windows Settings > Apps.", e, quiet); }
    }

    /// <summary>What is said at the end, with what is left for the user to do.</summary>
    /// <param name="cable">The voice was sent to other programs through a virtual cable.</param>
    internal static string Removed(IReadOnlyCollection<string> quieter, bool cable, int left, string target) => "BaseDeck was removed."
        + (cable ? "\n\nSwitch back to your real microphone in Discord and any other apps using the virtual cable, or others won't hear you." : "")
        + (quieter.Count > 0 ? $"\n\nThese apps were closed while the game/chat mix had lowered them, so Windows may launch them quieter: {string.Join(", ", quieter)}. " +
            "If any sound too quiet, turn them up in Windows Settings > System > Sound > Volume mixer." : "")
        + (left > 0 ? $"\n\n{left} file(s) that aren't part of BaseDeck were left in {target}." : "");

    /// <summary>
    /// BaseDeck puts volumes back when it closes; this is for when it didn't get to. Returns the programs that can't be
    /// helped now because they aren't running. Never in the way of uninstalling.
    /// </summary>
    private static List<string> PutVolumesBack(string data)
    {
        var journal = Audio.MixJournal.FileIn(data);
        if (AppEnv.Demo || !File.Exists(journal)) return [];
        // On another thread: Windows' volume mixer doesn't work with this one.
        var work = Task.Run(() => { using var windows = new Audio.WindowsMixSystem(); return Audio.MixCore.PutBackWhatIsLeft(windows, journal); });
        _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        try { if (work.Wait(5000)) return work.Result; App.Log("Windows Volume Mixer didn't respond."); }
        catch (AggregateException e) { App.Log(e); }
        return [];
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    private static int Failed(string message, Exception e, bool quiet)
    {
        App.Log(e);
        if (!quiet) UI.Prompt.Info(message, Title, warning: true);
        return 1;
    }

    private static bool CloseRunning(bool quiet) => ToClose(AppEnv.Demo).All(p => Close(p.Instance, p.Title, quiet));

    /// <summary>What can be using the installed files, or the headset.</summary>
    internal static IEnumerable<(string Instance, string Title)> ToClose(bool demo)
    {
        if (!demo) yield return (AppEnv.DemoInstance, "BaseDeck's demo"); // "Open the demo" starts the installed program, and the demo stays beside the clock
        yield return (AppEnv.InstanceName, Title);
        if (EarlierApp.InstanceName is { } earlier) yield return (earlier, EarlierApp.Title);
    }

    /// <summary>Ask a running copy to exit, and the user when that doesn't help.</summary>
    internal static bool Close(string instance, string title, bool quiet)
    {
        while (!SingleInstance.AskToQuit(instance, TimeSpan.FromSeconds(8)))
        {
            if (quiet || !UI.Prompt.AskConfirm($"{title} is still running. Right-click its tray icon, choose Exit, then click OK.", Title, "OK", "Cancel")) return false;
        }
        return true;
    }

    /// <summary>Parts of .NET are loaded when first needed, even while exiting, and soon they won't be where they are looked for.</summary>
    private static void LoadEverything()
    {
        foreach (var dll in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            try { System.Reflection.Assembly.Load(System.Reflection.AssemblyName.GetAssemblyName(dll)); }
            catch (Exception e) when (e is BadImageFormatException or IOException) { } // not a .NET library
        }
    }

    private const string DeleteTargetEnv = "BASEDECK_DELETE_DIR";
    private static readonly string DeleteScriptEncoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(
        "$p = $env:" + DeleteTargetEnv + "; " +
        "if ([string]::IsNullOrWhiteSpace($p)) { exit }; " +
        "for ($i = 0; $i -lt 20 -and (Test-Path -LiteralPath $p -PathType Container); $i++) { " +
        "Start-Sleep -Milliseconds 500; " +
        "Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue }"));

    internal static ProcessStartInfo DeleteAfterExitStartInfo(string folder)
    {
        var ps = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        };
        ps.ArgumentList.Add("-NoProfile");
        ps.ArgumentList.Add("-NonInteractive");
        ps.ArgumentList.Add("-WindowStyle");
        ps.ArgumentList.Add("Hidden");
        ps.ArgumentList.Add("-EncodedCommand");
        ps.ArgumentList.Add(DeleteScriptEncoded);
        // Passed through the process environment block rather than any shell command line so %, &, ", ', $, and spaces are never parsed.
        ps.Environment[DeleteTargetEnv] = folder;
        return ps;
    }

    /// <summary>This program can't delete itself while it runs.</summary>
    internal static void DeleteAfterExit(string folder)
    {
        if (!Directory.Exists(folder)) return;
        Process.Start(DeleteAfterExitStartInfo(folder))?.Dispose();
    }
}

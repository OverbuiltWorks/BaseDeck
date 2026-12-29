using System.IO;
using System.Windows;

namespace BaseDeck;

public partial class App : Application
{
    /// <summary>Never given back: Windows does that when the process has ended. Until then its files are in use, and the installer waits.</summary>
    private static SingleInstance? _single;
    private bool _errorShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (AppEnv.Testing) return;
        // Stay alive across pre-MainWindow dialogs (single-instance prompt, Store backup prompt, installer dialogs).
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // Anything that starts like this is a demo, also a misspelt one: it must never open the real headset.
        var demo = e.Args.FirstOrDefault(a => a.StartsWith("--demo", StringComparison.OrdinalIgnoreCase));
        if (demo != null) AppEnv.UseDemo();
        UI.Theme.Start();

        int probe = Array.IndexOf(e.Args, "--probe");
        if (probe >= 0 && !AppEnv.Demo)
        {
            string file = probe + 1 < e.Args.Length ? e.Args[probe + 1] : Path.Combine(AppEnv.DataDir, "probe.txt");
            string text;
            try { text = Task.Run(Probe.RunAsync).GetAwaiter().GetResult(); }
            catch (Exception ex) { text = "probe failed: " + ex; }
            if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllText(file, text);
            Shutdown();
            return;
        }

        if (e.Args.Contains("--install") || e.Args.Contains("--uninstall"))
        {
            bool quiet = e.Args.Contains("--quiet");
            Shutdown(e.Args.Contains("--install") ? Install.SetupCommands.Install(quiet) : Install.SetupCommands.Uninstall(quiet));
            return;
        }

        if (Install.StorePackage.Running && !AppEnv.Demo && Install.WinRtStartupTask.StartedAtSignIn()) AppEnv.StartMinimized = true;
        SingleInstance.Result Claim() => SingleInstance.Claim(AppEnv.InstanceName, askToShow: !AppEnv.StartMinimized,
            () => Dispatcher.BeginInvoke(() => (MainWindow as UI.MainWindow)?.ShowFromTray()), () => Dispatcher.BeginInvoke(Quit), out _single, Install.EarlierApp.InstanceName);
        var claim = Claim();
        // Never two at a time. At sign-in the one that came first stays, without a question.
        if (claim == SingleInstance.Result.EarlierRuns && !AppEnv.StartMinimized
            && UI.Prompt.AskConfirm($"{Install.EarlierApp.Title} (an earlier version of BaseDeck) is already running. Only one app can control the headset at a time.\n\nClose it and open BaseDeck?",
                "BaseDeck", "Close and open", "Cancel")
            && Install.SetupCommands.Close(Install.EarlierApp.InstanceName!, Install.EarlierApp.Title, quiet: false)) claim = Claim();
        if (claim != SingleInstance.Result.First)
        {
            if (claim == SingleInstance.Result.OtherSilent)
                UI.Prompt.Info("BaseDeck is already running. Double-click its icon in the system tray to open it (click the ^ arrow on the taskbar if it's hidden).\n\nIf you're launching a newer version, right-click the tray icon and choose Exit first.", "BaseDeck");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, a) =>
        {
            Log(a.Exception);
            a.Handled = true;
            if (_errorShown) return; // one message is enough; the rest is in the log
            _errorShown = true;
            UI.Prompt.Info($"Something went wrong: {a.Exception.Message}\n\nBaseDeck will stay open. If anything behaves unexpectedly, exit from the tray icon and reopen it. " +
                $"Details were written to {Path.Combine(Install.StorePackage.VisibleDataDir, "error.log")}.", "BaseDeck", warning: true);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { if (a.ExceptionObject is Exception ex) Log(ex); };
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        string? headset = demo?.Contains('=') == true ? demo[(demo.IndexOf('=') + 1)..].Trim().ToLowerInvariant() : null;
        if (headset != null && !AppServices.DemoNames.Contains(headset))
        {
            UI.Prompt.Info($"Unknown demo mode \"{headset}\". Available options: {string.Join(", ", AppServices.DemoNames)}.", "BaseDeck");
            headset = null;
        }
        Install.EarlierApp.TakeOverAtFirstStart();
        if (Install.StorePackage.Running) OfferSavedCopy();
        var main = new UI.MainWindow(AppEnv.Demo ? AppServices.Simulated(headset) : AppServices.Real());
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        base.OnStartup(e);
    }

    /// <summary>Removing the Store version deletes its files. At the first start of a new one, the copy in Documents can come back.</summary>
    private static void OfferSavedCopy()
    {
        if (AppEnv.Demo || AppEnv.StartMinimized || File.Exists(Path.Combine(AppEnv.DataDir, "settings.json"))) return;
        if (Install.UserFiles.FindCopy(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) is not { } copy) return;
        if (!UI.Prompt.AskConfirm($"Found a saved backup of your presets, settings, and headset state in:\n{copy}\n\nRestore it now?", "BaseDeck", "Restore backup", "Start fresh")) return;
        try { Install.UserFiles.Copy(copy, AppEnv.DataDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log(e);
            UI.Prompt.Info($"Couldn't read the full backup: {e.Message}\n\nYour backup is still intact in Documents.", "BaseDeck", warning: true);
        }
    }

    /// <summary>Exit as from the tray menu: pending changes are sent and saved first.</summary>
    internal void Quit()
    {
        (MainWindow as UI.MainWindow)?.ForceClose();
        Shutdown();
    }


    public static void Log(Exception ex) => ErrorLog.Write(ex.ToString());
    public static void Log(string message) => ErrorLog.Write(message);
}

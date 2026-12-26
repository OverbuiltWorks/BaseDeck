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
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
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
            && UI.Prompt.AskConfirm($"{Install.EarlierApp.Title}, the earlier version of BaseDeck, is running. Only one of them can control the headset.\n\nClose it and open BaseDeck?",
                "BaseDeck", "Close and open", "Cancel")
            && Install.SetupCommands.Close(Install.EarlierApp.InstanceName!, Install.EarlierApp.Title, quiet: false)) claim = Claim();
        if (claim != SingleInstance.Result.First)
        {
            if (claim == SingleInstance.Result.OtherSilent)
                UI.Prompt.Info("BaseDeck is already running. Double-click its icon beside the clock to open it. Can't see it? Click the ^ arrow there.\n\nIf you are opening a newer version, right-click that icon and choose Exit first, then open this one again.", "BaseDeck");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, a) =>
        {
            Log(a.Exception);
            a.Handled = true;
            if (_errorShown) return; // one message is enough; the rest is in the log
            _errorShown = true;
            UI.Prompt.Info($"Something went wrong: {a.Exception.Message}\n\nBaseDeck keeps running. If it behaves oddly, exit it from its tray icon and start it again. " +
                $"Details are in {Path.Combine(Install.StorePackage.VisibleDataDir, "error.log")}.", "BaseDeck", warning: true);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { if (a.ExceptionObject is Exception ex) Log(ex); };
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        string? headset = demo?.Contains('=') == true ? demo[(demo.IndexOf('=') + 1)..].Trim().ToLowerInvariant() : null;
        if (headset != null && !AppServices.DemoNames.Contains(headset))
        {
            UI.Prompt.Info($"There is no demo called \"{headset}\". These exist: {string.Join(", ", AppServices.DemoNames)}.", "BaseDeck");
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
        if (!UI.Prompt.AskConfirm($"There is a saved copy of your presets, settings, and headset backup in\n{copy}\n\nUse it?", "BaseDeck", "Use saved copy", "Start fresh")) return;
        try { Install.UserFiles.Copy(copy, AppEnv.DataDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log(e);
            UI.Prompt.Info($"The copy couldn't be read completely: {e.Message}\n\nIt is still in your Documents folder.", "BaseDeck", warning: true);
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

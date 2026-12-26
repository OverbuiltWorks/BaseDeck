using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using BaseDeck.Install;

namespace BaseDeck.UI;

// The app itself, on the settings page: start at sign-in, version, licence, installing, and the Store version's copy of the user's files.
public partial class MainWindow
{
    /// <summary>The project's page, once there is one (src/Directory.Build.props).</summary>
    private static readonly string? ProjectPage = typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value is { } url && url.StartsWith("https://", StringComparison.Ordinal) && !url.Contains("OWNER") ? url.TrimEnd('/') : null;

    private void ShowAbout()
    {
        bool store = _services.FromStore, installed = store || AppEnv.Demo || SetupCommands.RunsInstalled;
        AboutText.Text = $"BaseDeck {SetupCommands.Version}{(AppEnv.Demo && !store ? " (demo with a simulated headset)" : installed ? ". To remove it, use Windows' Settings > Apps." : ", not installed: it runs from the folder it was unpacked to.")}\n" +
            "Made for the Arctis Nova Pro Wireless. Other Arctis Nova headsets are only read, until an owner has tested them.\n" +
            "Free and open source, under the MIT license. Not made or endorsed by SteelSeries.";
        InstallBtn.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        DemoBtn.Visibility = AppEnv.Demo ? Visibility.Collapsed : Visibility.Visible;
        ProblemBtn.Visibility = ProjectPage != null ? Visibility.Visible : Visibility.Collapsed;
        StoreCopyPanel.Visibility = store ? Visibility.Visible : Visibility.Collapsed;
        if (EarlierApp.TakenOver)
            Notices.Show("takenover", NoticeKind.Info, $"Your settings and presets from {EarlierApp.Title} are here now. The old files were left where they are.", ("OK", () => Notices.Remove("takenover")));
    }

    private void OnLicence(object sender, RoutedEventArgs e) => new TextWindow("License", AboutTexts.Licence) { Owner = this }.ShowDialog();
    private void OnNotices(object sender, RoutedEventArgs e) => new TextWindow("Third-party notices", AboutTexts.Notices) { Owner = this }.ShowDialog();
    private void OnMaker(object sender, RoutedEventArgs e) => OpenLink(AppEnv.MakerPage);
    private void OnProblem(object sender, RoutedEventArgs e) => StartProgram("problem", ProjectPage + "/issues");
    /// <summary>A second one, which touches neither the headset nor the settings of this one.</summary>
    private void OnDemo(object sender, RoutedEventArgs e) => StartProgram("demo", Environment.ProcessPath!, "--demo");
    /// <summary>A second process, because this one has to be closed for it.</summary>
    private void OnInstall(object sender, RoutedEventArgs e) => StartProgram("install", Environment.ProcessPath!, "--install");

    private void StartProgram(string key, string file, string arguments = "")
    {
        try { Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { App.Log(ex); Notices.Show(key, NoticeKind.Error, ex.Message, ("OK", () => Notices.Remove(key))); }
    }

    private void OnStoreCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            StoreCopyText.Text = UserFiles.SaveCopy(AppEnv.DataDir, _services.Documents, DateTime.Now) is { } folder
                ? $"Saved in {folder}. When you install BaseDeck again, it offers to use this copy."
                : "There is nothing to save yet.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            StoreCopyText.Text = $"The copy couldn't be saved: {ex.Message}";
        }
    }

    // ---- Start at sign-in ------------------------------------------------------------------------

    /// <summary>BaseDeck will be there again after the PC was shut down. Remembered, because at the shutdown there is no time to ask.</summary>
    private bool _startsAtSignIn;
    private bool _otherCopyIsFine;

    private async void ShowStartup() => await ShowStartupAsync();

    private async Task ShowStartupAsync()
    {
        (bool On, string? Note) now;
        try { now = await _services.StartAtSignIn.ReadAsync(); }
        catch (Exception ex) when (IsRefusal(ex)) { App.Log(ex); now = (false, "Windows doesn't say whether BaseDeck starts at sign-in."); }
        bool was = _loading;
        _loading = true;
        StartupCheck.IsChecked = now.On;
        if (_welcome != null) _welcome.StartCheck.IsChecked = now.On;
        _loading = was;
        _startsAtSignIn = now.On && now.Note == null;
        bool starts = now.On && now.Note?.StartsWith(Install.RunKeyStart.OffInTaskManager) != true;
        PageGames.StartsWithWindows = starts;
        PageMic.ShowStart(starts, now.Note, canStart: starts == now.On);
        ShowScreenCare(); // it depends on this
        StartupNote.Text = now.Note;
        // After an update by hand the old folder would be back at the next sign-in.
        if (now.Note?.StartsWith(Install.RunKeyStart.OtherCopy) != true) Notices.Remove("othercopy");
        else if (!_otherCopyIsFine)
            Notices.Show("othercopy", NoticeKind.Info, $"At sign-in, Windows starts another copy of {AppEnv.Title}, perhaps an older one.",
                ("Start this one instead", async () => { await _services.StartAtSignIn.SetAsync(true); await ShowStartupAsync(); }),
                ("Leave it", () => { _otherCopyIsFine = true; Notices.Remove("othercopy"); }));
        StartupNote.Visibility = now.Note?.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool retryable = now.Note != null && (now.Note.StartsWith(Install.RunKeyStart.OtherCopy) || now.Note.Contains("Click Retry"));
        StartupRetryBtn.Visibility = retryable ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnStartupRetry(object sender, RoutedEventArgs e)
    {
        StartupRetryBtn.IsEnabled = false;
        try
        {
            await _services.StartAtSignIn.SetAsync(true);
            Notices.Remove("startup");
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            App.Log(ex);
            Notices.Show("startup", NoticeKind.Error, $"Windows didn't let BaseDeck change its start at sign-in: {ex.Message}", ("OK", () => Notices.Remove("startup")));
        }
        finally { StartupRetryBtn.IsEnabled = true; }
        await ShowStartupAsync();
    }

    private async void OnStartupToggle(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        try
        {
            await _services.StartAtSignIn.SetAsync(StartupCheck.IsChecked == true);
            Notices.Remove("startup");
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            App.Log(ex);
            Notices.Show("startup", NoticeKind.Error, $"Windows didn't let BaseDeck change its start at sign-in: {ex.Message}", ("OK", () => Notices.Remove("startup")));
        }
        await ShowStartupAsync();
    }

    private static bool IsRefusal(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException;
}

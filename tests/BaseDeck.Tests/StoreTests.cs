using System.IO;
using BaseDeck.Device;
using BaseDeck.Install;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The version from the Microsoft Store, with a simulated Windows: nothing here is packaged or registered.</summary>
internal static class StoreTests
{
    private sealed class FakeTask : IStartupTask
    {
        public StartupState State;
        public bool Broken;
        public Task<StartupState> StateAsync() => Broken ? throw new IOException("Windows didn't answer.") : Task.FromResult(State);
        public async Task<StartupState> EnableAsync()
        {
            await Task.Delay(10);
            if (Broken) throw new IOException("Windows didn't answer.");
            if (State == StartupState.Disabled) State = StartupState.Enabled;
            return State;
        }
        public Task DisableAsync() { if (State == StartupState.Enabled) State = StartupState.Disabled; return Task.CompletedTask; }
    }

    [Test] static async Task TheStartupTaskSaysWhatWindowsAllows()
    {
        var task = new FakeTask();
        string? other = null;
        var start = new StartupTaskStart(task, () => other);
        Check.Equal((false, null), await start.ReadAsync(), "off");
        await start.SetAsync(true);
        Check.Equal((true, null), await start.ReadAsync(), "on");
        await start.SetAsync(false);
        Check.Equal(StartupState.Disabled, task.State);
        task.State = StartupState.DisabledByUser;
        await start.SetAsync(true);
        var (on, note) = await start.ReadAsync();
        Check.True(!on && note!.Contains("Settings > Apps > Startup"), "only the user can turn it on again: " + note);
        task.State = StartupState.DisabledByPolicy;
        Check.True((await start.ReadAsync()) is (false, { } a) && a.Contains("administrator"), "policy off");
        task.State = StartupState.EnabledByPolicy;
        Check.True((await start.ReadAsync()) is (true, { } b) && b.Contains("administrator"), "policy on");
        task.State = StartupState.Enabled;
        other = "\"D:\\x.exe\" --minimized";
        Check.True((await start.ReadAsync()).Note!.Contains("non-Store copy"), "a second one from outside the Store");
    }

    [Test] static void WhateverWindowsRefusesIsAnExceptionTheAppExpects()
    {
        WinRtStartupTask.Check(0);
        WinRtStartupTask.Check(1); // S_FALSE
        // Invalid argument, no such interface, access denied, class not registered, element not found, not implemented.
        foreach (var hr in new[] { 0x80070057, 0x80004002, 0x80070005, 0x80040154, 0x80070490, 0x80004001 })
            Check.Throws<System.Runtime.InteropServices.COMException>(() => WinRtStartupTask.Check(unchecked((int)hr)), $"{hr:X8}");
    }

    [Test] static void TheRealDataFolderOfAPackageIsNamed()
    {
        const string local = @"D:\Profiles\someone\AppData\Local";
        Check.Equal(local + @"\App", StorePackage.VisiblePath(local + @"\App", null, local), "not packaged");
        Check.Equal(local + @"\Packages\App_123\LocalCache\Local\App", StorePackage.VisiblePath(local + @"\App", "App_123", local));
        Check.Equal(@"D:\Temp\demo", StorePackage.VisiblePath(@"D:\Temp\demo", "App_123", local), "the demo's folder");
        Check.True(!StorePackage.Running, "the tests aren't packaged");
        const string store = @"C:\Program Files\WindowsApps\App_1.1.0.0_x64__123";
        Check.True(StorePackage.IsOurs(store, store + @"\BaseDeck\") && StorePackage.IsOurs(store, store + "\\"), "the Store version");
        Check.True(!StorePackage.IsOurs(@"C:\Windows\ImmersiveControlPanel", local + @"\Programs\BaseDeck\") && !StorePackage.IsOurs(store, store + @"0\") && !StorePackage.IsOurs(null, store), "started by Windows' Settings or another Store app");
    }

    [Test] static void ACopyInDocumentsBringsEverythingBack()
    {
        using var r = new InstallTests.Rig();
        string data = Path.Combine(r.Root, "private"), documents = Path.Combine(r.Root, "Documents"), fresh = Path.Combine(r.Root, "fresh");
        Directory.CreateDirectory(documents);
        var day = new DateTime(2026, 3, 4);
        Check.Equal(null, UserFiles.SaveCopy(data, documents, day), "nothing to save");
        Check.Equal(null, UserFiles.FindCopy(documents));
        InstallTests.Rig.Write(Path.Combine(data, "settings.json"), """{"VolumeBridge":true}""");
        InstallTests.Rig.Write(Path.Combine(data, "my-presets", "Mine.json"), "{}");
        InstallTests.Rig.Write(Path.Combine(data, "error.log"), "x");
        var first = UserFiles.SaveCopy(data, documents, day)!;
        InstallTests.Rig.Write(Path.Combine(data, "headset-before-12E0.json"), "{}");
        Directory.SetCreationTimeUtc(first, DateTime.UtcNow.AddDays(-1));
        var second = UserFiles.SaveCopy(data, documents, day)!;
        Check.True(first.EndsWith("backup 2026-03-04") && second.EndsWith("backup 2026-03-04 (2)"), "an earlier copy is never replaced");
        Check.Equal(second, UserFiles.FindCopy(documents), "the newest");
        Check.Equal(3, UserFiles.Copy(second, fresh), "files");
        Check.True(File.Exists(Path.Combine(fresh, "my-presets", "Mine.json")) && !File.Exists(Path.Combine(fresh, "error.log")), "the user's own files only");
    }

    [Test] static Task TheStoreVersionLeavesInstallingToWindows() => Ui.Run(async () =>
    {
        foreach (var f in Directory.GetFiles(AppEnv.DataDir)) File.Delete(f);
        File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
        string documents = Directory.CreateTempSubdirectory("BaseDeck-documents-").FullName;
        var task = new FakeTask { State = StartupState.DisabledByUser };
        var w = new MainWindow(new AppServices
        {
            OpenStation = () => new SimulatedStation().Open(), Audio = new Audio.SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero,
            FromStore = true, Documents = documents, StartAtSignIn = new StartupTaskStart(task, () => null),
        });
        Ui.ShowOffScreen(w);
        w.ShowPage(w.TabSettings);
        await Ui.Idle(100);
        try
        {
            Check.True(!w.InstallBtn.IsVisible && w.StoreCopyBtn.IsVisible && w.AboutText.Text.Contains("Settings > Apps"), "no installing, but a copy");
            Check.True(w.StartupCheck.IsChecked == false && w.StartupNote.Text.Contains("Turned off in Windows"), "the note: " + w.StartupNote.Text);
            w.StartupCheck.IsChecked = true;
            await Check.Eventually(() => w.StartupCheck.IsChecked == false, "goes back when Windows refuses");
            task.State = StartupState.Disabled;
            w.StartupCheck.IsChecked = true;
            await Check.Eventually(() => task.State == StartupState.Enabled && w.StartupCheck.IsChecked == true && !w.StartupNote.IsVisible, "works");
            w.StoreCopyBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check.True(Directory.GetDirectories(documents).Length == 1 && w.StoreCopyText.Text.Contains("Saved in"), "saved: " + w.StoreCopyText.Text);
        }
        finally
        {
            w.ForceClose();
            Directory.Delete(documents, true);
        }
    });

    [Test] static Task ATaskThatDoesNotAnswerIsTold() => Ui.Run(async () =>
    {
        var w = new MainWindow(new AppServices
        {
            OpenStation = () => null, Audio = new Audio.SimulatedAudio(), ShowTray = false,
            FromStore = true, StartAtSignIn = new StartupTaskStart(new FakeTask { Broken = true }, () => null),
        });
        Ui.ShowOffScreen(w);
        w.ShowPage(w.TabSettings);
        await Ui.Idle(100);
        try
        {
            Check.True(w.StartupNote.Text.Contains("didn't report"), "note: " + w.StartupNote.Text);
            w.StartupCheck.IsChecked = true;
            await Check.Eventually(() => w.Notices.IsShown("startup") && w.StartupCheck.IsChecked == false, "told");
        }
        finally { w.ForceClose(); File.Delete(ErrorLog.FilePath); }
    });

    [Test] static Task LicenceAndNoticesCanBeRead() => Ui.Run(async () =>
    {
        Check.True(AboutTexts.Licence.StartsWith("MIT License") && AboutTexts.Notices.Contains("Desktop Runtime") && AboutTexts.Notices.Contains("Jaakko Pasanen"), "texts");
        var w = new TextWindow("Licence", AboutTexts.Licence);
        Ui.ShowOffScreen(w);
        await Ui.Idle(100);
        Check.True(w.Text.IsReadOnly && w.Text.Focusable && w.Text.ActualHeight > 200, "readable with the keyboard");
        w.Close();
        Check.True(Version.TryParse(SetupCommands.Version, out var v) && v.Build >= 0 && v.Revision < 0, "three numbers, without a commit: " + SetupCommands.Version);
        var product = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(App).Assembly.Location);
        Check.Equal((AppEnv.Title, SetupCommands.Version, AppEnv.Maker), (product.ProductName, product.ProductVersion, product.CompanyName), "what code signing compares");
    });
}

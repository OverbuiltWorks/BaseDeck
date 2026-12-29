using System.IO;
using BaseDeck.Install;

namespace BaseDeck.Tests;

/// <summary>Installing and removing, with folders and a registry of their own.</summary>
internal static class InstallTests
{
    internal sealed class FakeRegistry : IUserRegistry
    {
        public readonly Dictionary<string, object> Values = new(StringComparer.OrdinalIgnoreCase);
        public object? Get(string key, string name) => Values.GetValueOrDefault($"{key}|{name}");
        public void Set(string key, string name, object value) => Values[$"{key}|{name}"] = value;
        public void Delete(string key, string name) => Values.Remove($"{key}|{name}");
        public void DeleteKey(string key) { foreach (var k in Values.Keys.Where(k => k.StartsWith(key + "|", StringComparison.OrdinalIgnoreCase)).ToList()) Values.Remove(k); }
    }

    internal sealed class Rig : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("BaseDeck-setup-").FullName;
        public readonly FakeRegistry Registry = new();
        public readonly SetupPlaces Places;
        public string Download => Path.Combine(Root, "download");
        public string Trash => Path.Combine(Root, "trash");

        public Rig()
        {
            Places = new(Path.Combine(Root, "Programs"), Path.Combine(Root, "Start Menu"), Path.Combine(Root, "Data"), Registry) { Desktop = Path.Combine(Root, "Desktop") };
            Write(Path.Combine(Places.Data, "my-presets", "Mine.json"), "{}");
        }
        public static void Write(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        /// <summary>A folder build with these files.</summary>
        public void Unpack(string content, params string[] files)
        {
            if (Directory.Exists(Download)) Directory.Delete(Download, true);
            foreach (var f in files.Append(Setup.ExeName).Append("BaseDeck.dll")) Write(Path.Combine(Download, f), content);
            File.WriteAllLines(Path.Combine(Download, Setup.ListName), files.Append(Setup.ExeName).Append("BaseDeck.dll"));
        }
        public string In(string f) => Path.Combine(Places.Target, f);
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Test] static void InstallAndRemoveLeaveNothingButThePresets()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll", @"cs\b.dll");
        Setup.Install(r.Download + @"\", r.Places, "1.1.0");
        Check.True(File.Exists(r.In(Setup.ExeName)) && File.Exists(r.In(@"cs\b.dll")) && File.Exists(r.In(Setup.ListName)), "files");
        Check.Equal(r.Places.Exe, ShellLink.TargetOf(r.Places.DesktopShortcut), "desktop shortcut by default");
        Check.True(!File.Exists(r.Places.Shortcut), "Start menu shortcut unchecked by default");
        Check.Equal($"\"{r.Places.Exe}\" --uninstall", (string)r.Registry.Get(Setup.UninstallKey, "UninstallString")!);
        Check.Equal(AppEnv.Maker, (string)r.Registry.Get(Setup.UninstallKey, "Publisher")!);
        Check.Equal(AppEnv.MakerPage, (string)r.Registry.Get(Setup.UninstallKey, "URLInfoAbout")!);
        Check.Equal(AppEnv.MakerPage, (string)r.Registry.Get(Setup.UninstallKey, "HelpLink")!);
        Check.True(r.Registry.Get(Setup.RunKey, "BaseDeck") == null, "doesn't start at sign-in unasked");
        r.Registry.Set(Setup.RunKey, "BaseDeck", $"\"{r.Places.Exe}\" --minimized");
        r.Registry.Set(Setup.RunKey, "SomethingElse", "x");

        Check.Equal(0, Setup.Uninstall(r.Places, r.Trash, deleteData: false).Count, "left behind");
        Check.True(!Directory.Exists(r.Places.Target) && !File.Exists(r.Places.DesktopShortcut) && !File.Exists(r.Places.Shortcut), "removed");
        Check.Equal(Setup.RunKey + "|SomethingElse", string.Join(",", r.Registry.Values.Keys), "registry");
        Check.True(File.Exists(Path.Combine(r.Places.Data, "my-presets", "Mine.json")), "presets kept");
    }

    [Test] static void TheChoicesAreFollowedAndKept()
    {
        using var r = new Rig();
        r.Unpack("1");
        var p = r.Places;
        Check.Equal(new SetupChoices(p.Programs, StartMenu: false, Desktop: true, WithWindows: false, Launch: false), SetupChoices.Now(p), "at first: Desktop checked, Start menu and Launch unchecked");
        Setup.Install(r.Download, p, "1", new(p.Programs, StartMenu: false, Desktop: true, WithWindows: true));
        Check.True(!File.Exists(p.Shortcut) && ShellLink.TargetOf(p.DesktopShortcut) == p.Exe && r.Registry.Get(Setup.RunKey, "BaseDeck") is string, "as chosen");
        r.Unpack("2");
        Setup.Install(r.Download, p, "2"); // an update without questions
        Check.Equal(new SetupChoices(p.Programs, StartMenu: false, Desktop: true, WithWindows: true, Launch: false), SetupChoices.Now(p), "an update keeps them");
        Setup.Install(r.Download, p, "2", new(p.Programs, StartMenu: true, Desktop: false, WithWindows: false));
        Check.True(File.Exists(p.Shortcut) && !File.Exists(p.DesktopShortcut) && r.Registry.Get(Setup.RunKey, "BaseDeck") == null, "and they can be changed");
        Check.Equal(new SetupChoices(p.Programs, StartMenu: true, Desktop: false, WithWindows: false, Launch: false), SetupChoices.Now(p), "and the next update keeps the changed shortcuts");
        Directory.CreateDirectory(p.Desktop);
        ShellLink.Create(p.DesktopShortcut, @"C:\Windows\notepad.exe", "the user's own");
        Setup.Uninstall(p, r.Trash, deleteData: false);
        Check.True(File.Exists(p.DesktopShortcut), "a shortcut to something else isn't ours, whatever its name");
    }

    [Test] static void ItCanGoToAnotherFolderAndComesOutOfTheOldOne()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll");
        var p = r.Places;
        Setup.Install(r.Download, p, "1", new(p.Programs, true, true, true));
        Rig.Write(r.In("mine.txt"), "the user's");
        string games = Path.Combine(r.Root, "My games");
        var to = p.In(games);
        Check.True(to.Target == Path.Combine(games, "BaseDeck") && p.In(to.Target).Target == to.Target, "a folder of its own: " + to.Target);
        Check.Equal(null, Setup.WhyNotIn(to, p), "possible");
        r.Unpack("2", "a.dll");
        Setup.Install(r.Download, to, "2", new(to.Programs, true, true, true), before: p.Exe);
        Setup.RemoveFrom(p);
        Check.Equal(r.In("mine.txt"), string.Join("|", Directory.GetFiles(p.Target, "*", SearchOption.AllDirectories)), "only the user's file is left in the old folder");
        Check.True(ShellLink.TargetOf(to.Shortcut) == to.Exe && ShellLink.TargetOf(to.DesktopShortcut) == to.Exe && ((string)r.Registry.Get(Setup.RunKey, "BaseDeck")!).Contains(to.Exe), "everything leads to the new one");
        Check.Equal(games, SetupPlaces.ProgramsOf(r.Registry, "BaseDeck"), "found again by the next update and by the removal");
        Rig.Write(Path.Combine(games, "Other", "game.exe"), "x");
        Check.Equal(0, Setup.Uninstall(to, Setup.TrashFor(to), deleteData: false).Count, "left behind");
        foreach (var trash in Directory.GetDirectories(games, "BaseDeck.removed-*")) Directory.Delete(trash, true);
        Check.Equal(Path.Combine(games, "Other"), string.Join("|", Directory.GetFileSystemEntries(games)), "nothing of ours, and nothing else touched");
        Check.True(!File.Exists(to.Shortcut) && !File.Exists(to.DesktopShortcut) && r.Registry.Values.Count == 0, "no shortcut or entry: " + string.Join("|", r.Registry.Values.Keys));
    }

    [Test] static void ItRefusesFoldersThatAreNotSafe()
    {
        using var r = new Rig();
        var p = r.Places;
        string full = Path.Combine(r.Root, "Work");
        Rig.Write(Path.Combine(full, "BaseDeck", "source.cs"), "a folder of the same name with somebody's work");
        Check.True(Setup.WhyNotIn(p.In(full), p)!.Contains("contains other files"), "somebody's files");
        Check.True(Setup.WhyNotIn(p.In(Path.Combine(full, "BaseDeck")), p)!.Contains("contains other files"), "also when chosen itself");
        Check.True(Setup.WhyNotIn(p.In(p.Data), p)!.Contains("your settings"), "inside the settings");
        var beside = p with { Data = Path.Combine(r.Root, "Local", "BaseDeck") };
        Check.True(Setup.WhyNotIn(beside.In(Path.Combine(r.Root, "Local")), beside)!.Contains("your settings"), "the settings' own folder");
        Check.True(Setup.WhyNotIn(p.In(@"\\server\share"), p) != null && Setup.WhyNotIn(p.In("somewhere"), p) != null, "not on this PC");
        Check.True(File.Exists(Path.Combine(full, "BaseDeck", "source.cs")) && Directory.GetFileSystemEntries(full).Length == 1, "and nothing was touched");
    }

    internal static bool IsMarkedAsDownload(string file)
    {
        try { using var s = new FileStream(file + ":Zone.Identifier", FileMode.Open, FileAccess.Read); return true; }
        catch (FileNotFoundException) { return false; }
    }

    [Test] static void TheInstalledProgramIsNotMarkedAsADownload()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll");
        foreach (var f in new[] { Setup.ExeName, "a.dll" })
        {
            var file = Path.Combine(r.Download, f);
            File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            Check.True(IsMarkedAsDownload(file), "the unpacked file is marked");
        }
        Setup.Install(r.Download, r.Places, "1");
        Check.Equal("1,1", File.ReadAllText(r.In("a.dll")) + "," + File.ReadAllText(r.Places.Exe), "copied");
        Check.True(!IsMarkedAsDownload(r.Places.Exe) && !IsMarkedAsDownload(r.In("a.dll")), "the installed ones aren't");
        Check.True(!File.GetAttributes(r.In("a.dll")).HasFlag(FileAttributes.ReadOnly), "and can be updated");
        foreach (var f in Directory.GetFiles(r.Download)) File.SetAttributes(f, FileAttributes.Normal);
    }

    [Test] static void DataIsDeletedOnlyWhenAsked()
    {
        using var r = new Rig();
        r.Unpack("1");
        Setup.Install(r.Download, r.Places, "1");
        Setup.Uninstall(r.Places, r.Trash, deleteData: true);
        Check.True(!Directory.Exists(r.Places.Data), "data deleted");
    }

    [Test] static void AnUpdateReplacesTheProgramAndKeepsForeignFiles()
    {
        using var r = new Rig();
        r.Unpack("1", "old.dll", "a.dll");
        Setup.Install(r.Download, r.Places, "1");
        Rig.Write(r.In("notes.txt"), "mine");
        r.Registry.Set(Setup.RunKey, "BaseDeck", @"""D:\Portable\BaseDeck.exe"" --minimized");
        r.Unpack("2", "a.dll", "new.dll");
        Setup.Install(r.Download, r.Places, "2");
        Check.Equal("2", File.ReadAllText(r.In("a.dll")));
        Check.True(File.Exists(r.In("new.dll")) && !File.Exists(r.In("old.dll")), "old files gone");
        Check.Equal("mine", File.ReadAllText(r.In("notes.txt")), "the user's file");
        Check.Equal($"\"{r.Places.Exe}\" --minimized", (string)r.Registry.Get(Setup.RunKey, "BaseDeck")!, "starts the installed copy");
        Check.Equal("BaseDeck", string.Join(",", Directory.GetDirectories(r.Places.Programs).Select(Path.GetFileName)), "nothing beside it");

        var left = Setup.Uninstall(r.Places, r.Trash, false);
        Check.True(left.Count == 1 && File.Exists(r.In("notes.txt")), "the user's file is left and reported");
    }

    [Test] static void AFailedUpdateLeavesTheOldVersion()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll");
        Setup.Install(r.Download, r.Places, "1");
        r.Unpack("2", "a.dll");
        File.Delete(Path.Combine(r.Download, "a.dll"));
        Check.Throws<FileNotFoundException>(() => Setup.Install(r.Download, r.Places, "2"), "incomplete download");
        Check.Equal("1", File.ReadAllText(r.In("a.dll")));
        r.Unpack("2", "a.dll");
        using (File.Open(r.In("a.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Throws<IOException>(() => Setup.Install(r.Download, r.Places, "2"), "file in use");
        Check.Equal("1", File.ReadAllText(r.In("a.dll")));
        Check.Equal("1", (string)r.Registry.Get(Setup.UninstallKey, "DisplayVersion")!);
    }

    [Test] static void AnUninstallThatFailsCanBeTriedAgain()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll", "b.dll");
        Setup.Install(r.Download, r.Places, "1");
        foreach (var busy in new[] { Path.Combine(r.Places.Data, "my-presets", "Mine.json"), r.In("b.dll") })
        {
            using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None))
                Check.Throws<IOException>(() => Setup.Uninstall(r.Places, r.Trash, deleteData: true), busy);
            Check.True(File.Exists(r.Places.Exe) && File.Exists(r.In("a.dll")) && File.Exists(r.Places.DesktopShortcut) && r.Registry.Get(Setup.UninstallKey, "UninstallString") != null, "all still there");
        }
        Setup.Uninstall(r.Places, r.Trash, deleteData: true);
        Check.True(!Directory.Exists(r.Places.Target) && !Directory.Exists(r.Places.Data), "gone");
    }

    [Test] static void FailedUninstallDoesNotWipeUserData()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll", "b.dll");
        Setup.Install(r.Download, r.Places, "1");
        string preset = Path.Combine(r.Places.Data, "my-presets", "Mine.json");
        string settings = Path.Combine(r.Places.Data, "settings.json");
        Rig.Write(settings, """{"VolumeBridge":false}""");

        using (File.Open(r.In("b.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Throws<IOException>(() => Setup.Uninstall(r.Places, r.Trash, deleteData: true), "locked program file");

        Check.True(File.Exists(preset) && File.Exists(settings), "user presets and settings survived failed uninstall");
        Check.True(File.Exists(r.Places.Exe) && File.Exists(r.In("a.dll")) && File.Exists(r.Places.DesktopShortcut), "program files rolled back");
        Check.True(r.Registry.Get(Setup.UninstallKey, "UninstallString") != null, "registry kept");

        using (File.Open(preset, FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Throws<IOException>(() => Setup.Uninstall(r.Places, r.Trash, deleteData: true), "locked data file");

        Check.True(File.Exists(preset) && File.Exists(settings), "user data untouched when locked");
        Check.True(File.Exists(r.Places.Exe) && File.Exists(r.In("a.dll")) && File.Exists(r.In("b.dll")), "program files rolled back when data move fails");

        Setup.Uninstall(r.Places, r.Trash, deleteData: true);
        Check.True(!Directory.Exists(r.Places.Target) && !Directory.Exists(r.Places.Data), "both removed once free");
        Check.Equal(0, Directory.GetDirectories(r.Root, "Data.removed-*").Length, "no staged data folder left behind");
    }

    [Test] static async Task DeleteAfterExitHandlesHostilePathsWithoutShellInterpolation()
    {
        foreach (var synthetic in new[] { @"C:\Temp\a & calc", @"C:\Temp\%TEMP%\dir", @"C:\Temp\a"" & calc & ""b", @"C:\Temp\$(calc) ; echo hi" })
        {
            var psi = SetupCommands.DeleteAfterExitStartInfo(synthetic);
            Check.True(!psi.FileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase), "never invokes cmd.exe");
            Check.Equal("", psi.Arguments, "never uses raw command string");
            Check.True(psi.ArgumentList.All(a => !a.Contains(synthetic, StringComparison.Ordinal)), "path never interpolated into argv");
            Check.Equal(synthetic, psi.Environment["BASEDECK_DELETE_DIR"], "passed verbatim via environment");
        }

        using var r = new Rig();
        string marker = Path.Combine(r.Root, "pwned.txt");
        string keep = Path.Combine(r.Root, "keep.txt");
        Rig.Write(keep, "safe");
        string[] hostileNames =
        [
            "dir & calc",
            "x %TEMP% y",
            "$(New-Item pwned) ; calc",
            "quoted 'name' [1] (x)",
        ];
        var folders = hostileNames.Select(n => Path.Combine(r.Root, n, "BaseDeck.removed-1")).ToArray();
        foreach (var f in folders)
        {
            Rig.Write(Path.Combine(f, "BaseDeck.dll"), "1");
            SetupCommands.DeleteAfterExit(f);
        }
        await Check.Eventually(() => folders.All(f => !Directory.Exists(f)), "all hostile folders deleted", 10000);
        Check.True(File.Exists(keep), "sibling untouched");
        Check.True(!File.Exists(marker), "no command execution side effect");
    }

    [Test] static void AnInterruptedUpdateLosesNothing()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll");
        Setup.Install(r.Download, r.Places, "1");
        Rig.Write(r.In("notes.txt"), "mine");
        Directory.Move(r.Places.Target, r.Places.Target + ".update-old"); // the PC went off between the two moves
        r.Unpack("2", "a.dll");
        Setup.Install(r.Download, r.Places, "2");
        Check.Equal("2,mine", File.ReadAllText(r.In("a.dll")) + "," + File.ReadAllText(r.In("notes.txt")));

        Rig.Write(Path.Combine(r.Places.Target + ".update-old", "notes.txt"), "older"); // and once while bringing files back
        Setup.Install(r.Download, r.Places, "2");
        Check.Equal("mine,older", File.ReadAllText(r.In("notes.txt")) + "," + File.ReadAllText(r.In("notes.txt.kept")));
        r.Unpack("3", "a.dll", "b.dll");
        Setup.Install(r.Download, r.Places, "3");
        Directory.Move(r.Places.Target, r.Places.Target + ".x");
        Setup.Install(r.Download, r.Places, "3");
        Directory.Move(r.Places.Target + ".x", r.Places.Target + ".update-old"); // while deleting the old version
        File.Delete(Path.Combine(r.Places.Target + ".update-old", "BaseDeck.dll"));
        foreach (var n in new[] { "notes.txt", "notes.txt.kept" }) File.Move(Path.Combine(r.Places.Target + ".update-old", n), r.In(n));
        Setup.Install(r.Download, r.Places, "3");
        Check.True(!File.Exists(r.In("b.dll.kept")), "its own files aren't taken for the user's");
        Directory.CreateDirectory(r.Places.Target + ".update-old");
        Rig.Write(Path.Combine(r.Places.Target + ".update-old", Setup.ExeName), "1");
        Check.Equal(2, Setup.Uninstall(r.Places, r.Trash, false).Count, "only the two notes are left");
        Check.Equal("BaseDeck", string.Join(",", Directory.GetDirectories(r.Places.Programs).Select(Path.GetFileName)), "nothing beside it");
    }

    [Test] static void WhatIsBehindALinkIsNotTouched()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll");
        Setup.Install(r.Download, r.Places, "1");
        var elsewhere = Path.Combine(r.Root, "elsewhere");
        Rig.Write(Path.Combine(elsewhere, "x.txt"), "x");
        Directory.CreateDirectory(Path.Combine(elsewhere, "empty"));
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{r.In("link")}\" \"{elsewhere}\"") { CreateNoWindow = true })!) p.WaitForExit();
        Setup.Install(r.Download, r.Places, "2");
        Check.True(File.Exists(r.In(@"link\x.txt")), "the link was brought along");
        Check.Equal(1, Setup.Uninstall(r.Places, r.Trash, false).Count, "left behind: the link");
        Check.True(File.Exists(Path.Combine(elsewhere, "x.txt")) && Directory.Exists(Path.Combine(elsewhere, "empty")), "untouched");
        Directory.Delete(r.In("link"));
    }

    [Test] static void AListFullOfZerosDoesNotStopTheUninstall()
    {
        using var r = new Rig();
        r.Unpack("1");
        Setup.Install(r.Download, r.Places, "1");
        File.WriteAllBytes(r.In(Setup.ListName), new byte[500]);
        Setup.Uninstall(r.Places, r.Trash, false);
        Check.True(!File.Exists(r.Places.Exe), "removed");
    }

    [Test] static void ASingleFileIsInstalledWithoutItsNeighbours()
    {
        using var r = new Rig();
        Rig.Write(Path.Combine(r.Download, Setup.ExeName), "1");
        Rig.Write(Path.Combine(r.Download, "holiday.jpg"), "private");
        Setup.Install(r.Download, r.Places, "1");
        Check.Equal(Setup.ExeName, string.Join(",", Directory.GetFiles(r.Places.Target).Select(Path.GetFileName)));
    }

    [Test] static async Task TheMovedProgramIsDeletedAfterwards()
    {
        using var r = new Rig();
        string trash = Path.Combine(r.Root, "A & B (x)", "BaseDeck.removed-1"), neighbour = Path.Combine(r.Root, "A & B (x)", "keep.txt");
        Rig.Write(Path.Combine(trash, "cs", "a.dll"), "1");
        Rig.Write(neighbour, "x");
        using (File.Open(Path.Combine(trash, "cs", "a.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) // still running
        {
            SetupCommands.DeleteAfterExit(trash);
            await Task.Delay(1500);
        }
        await Check.Eventually(() => !Directory.Exists(trash), "deleted once it is free", 8000);
        Check.True(File.Exists(neighbour), "only that folder");
    }

    [Test] static void OnlyOneInstallationAtATime()
    {
        using (var first = SetupCommands.OnlyOne())
        {
            Check.True(first != null, "nobody else");
            Check.True(SetupCommands.OnlyOne() == null, "the second one is turned away");
            // Test mode is demo mode: it would only go through the motions in the tests' own folder.
            Check.Equal(1, SetupCommands.Install(quiet: true), "exit code");
            Check.True(File.ReadAllText(ErrorLog.FilePath).Contains("already being installed"), "and says why");
            File.Delete(ErrorLog.FilePath);
        }
        using var next = SetupCommands.OnlyOne();
        Check.True(next != null, "free again");
    }

    [Test] static void ADemoThatWasLeftOpenIsClosedToo()
    {
        var was = (AppEnv.Demo, AppEnv.DataDir, AppEnv.PipeName);
        string demo;
        try { AppEnv.UseDemo(); demo = AppEnv.InstanceName; }
        finally { (AppEnv.Demo, AppEnv.DataDir, AppEnv.PipeName) = was; }
        Check.Equal(demo, SetupCommands.ToClose(demo: false).First().Instance, "it runs from the same files");
        Check.Equal(AppEnv.InstanceName, SetupCommands.ToClose(demo: true).First().Instance, "a trial closes only itself");
    }

    [Test] static void WhatAnEarlierRemovalLeftIsDeleted()
    {
        using var r = new Rig();
        void Leave() => Rig.Write(Path.Combine(r.Places.Programs, "BaseDeck.removed-1", "BaseDeck.dll"), "x");
        Rig.Write(Path.Combine(r.Places.Programs, "BaseDeck Tools", "keep.txt"), "x");
        string[] Left() => Directory.GetDirectories(r.Places.Programs, "*.removed-*");
        r.Unpack("1", "a.dll");
        Leave();
        Setup.Install(r.Download, r.Places, "1");
        Check.Equal(0, Left().Length, "after installing");
        Leave();
        using (File.OpenRead(Path.Combine(r.Places.Programs, "BaseDeck.removed-1", "BaseDeck.dll"))) Setup.Install(r.Download, r.Places, "2");
        Check.Equal(1, Left().Length, "one in use is no reason to fail");
        Setup.Uninstall(r.Places, r.Trash, deleteData: false);
        Check.True(Left().Length == 0 && File.Exists(Path.Combine(r.Places.Programs, "BaseDeck Tools", "keep.txt")), "after removing, and only those");
    }

    [Test] static async Task FoldersWithOtherLettersWork()
    {
        using var r = new Rig();
        string user = Path.Combine(r.Root, "Иван 太郎 & 100% (x)");
        var places = r.Places with { Programs = Path.Combine(user, "Programs"), StartMenu = Path.Combine(user, "Start"), Desktop = Path.Combine(user, "Desktop") };
        r.Unpack("1", "a.dll");
        Setup.Install(r.Download, places, "1", new(places.Programs, StartMenu: true, Desktop: true, WithWindows: false));
        Check.Equal(places.Exe, ShellLink.TargetOf(places.Shortcut), "Start menu shortcut");
        Check.Equal(places.Exe, ShellLink.TargetOf(places.DesktopShortcut), "Desktop shortcut");
        string trash = Setup.TrashFor(places);
        Setup.Uninstall(places, trash, false);
        SetupCommands.DeleteAfterExit(trash);
        await Check.Eventually(() => !Directory.Exists(trash), "deleted", 8000);
    }

    [Test] static void ADamagedListCannotReachOtherFolders()
    {
        using var r = new Rig();
        r.Unpack("1", "a.dll");
        Setup.Install(r.Download, r.Places, "1");
        var other = Path.Combine(r.Root, "Programs", "other.txt");
        Rig.Write(other, "x");
        File.AppendAllLines(r.In(Setup.ListName), [@"..\other.txt", other]);
        Setup.Uninstall(r.Places, r.Trash, false);
        Check.True(File.Exists(other), "untouched");
    }

    [Test] static void UninstallingSaysWhatIsLeftToDo()
    {
        Check.Equal("BaseDeck was removed.", SetupCommands.Removed([], cable: false, 0, "X"));
        var all = SetupCommands.Removed(["Game", "Player"], cable: true, 2, "X");
        Check.True(all.Contains("real microphone") && all.Contains("Game, Player") && all.EndsWith("2 file(s) that aren't part of BaseDeck were left in X."), all);
    }

    [Test] static void ShouldLaunchRespectsInteractiveCheckboxAndQuietUpdates()
    {
        var defaultChoices = new SetupChoices(@"C:\Programs", StartMenu: false, Desktop: true, WithWindows: false, Launch: false);
        var optInLaunch = defaultChoices with { Launch = true };
        Check.Equal(false, SetupCommands.ShouldLaunch(quiet: false, defaultChoices, startAgain: false), "interactive install does not launch by default");
        Check.Equal(true, SetupCommands.ShouldLaunch(quiet: false, optInLaunch, startAgain: false), "interactive install launches when Launch is checked");
        Check.Equal(false, SetupCommands.ShouldLaunch(quiet: true, null, startAgain: false), "quiet fresh install does not launch");
        Check.Equal(true, SetupCommands.ShouldLaunch(quiet: true, null, startAgain: true), "quiet update over running instance restarts");
    }

    /// <summary>Windows' protection against ransomware keeps programs from writing to the desktop, and a synced one can be away.</summary>
    [Test] static void AShortcutThatCannotBeMadeDoesNotUndoTheInstallation()
    {
        using var r = new Rig();
        string blocked = Path.Combine(r.Root, "not a folder");
        File.WriteAllText(blocked, "");
        var places = r.Places with { Desktop = blocked };
        r.Unpack("1", "a.dll");
        var missing = Setup.Install(r.Download, places, "1", new(places.Programs, StartMenu: true, Desktop: true, WithWindows: false));
        Check.Equal("Desktop", string.Join(",", missing), "what is told");
        Check.True(SetupCommands.Installed(missing, places.Exe) is var said && said.Contains("Desktop") && said.Contains(places.Exe), "where the program is, too");
        Check.True(!SetupCommands.Installed([], places.Exe).Contains("shortcut"), "nothing to say when all went well");
        Check.True(File.Exists(places.Shortcut), "the other shortcut is made all the same");
        Check.True(File.Exists(places.Exe), "the program is there");
        Check.Equal($"\"{places.Exe}\" --uninstall", r.Registry.Get(Setup.UninstallKey, "UninstallString") as string, "and Windows can remove it");
    }
}

using System.IO;
using System.Text.Json.Nodes;
using BaseDeck.Install;

namespace BaseDeck.Tests;

/// <summary>An app with a new name takes the place of the one with the old name. "New" stands for the new name here, whatever it is by now.</summary>
internal static class EarlierAppTests
{
    private const string Settings = """
        {"VolumeBridge": false, "Favorites": ["BaseDeck|Balanced", "My presets|Mine"], "LastPresetKey": "BaseDeck|Balanced", "Apps": {"game.exe": {"Preset": "BaseDeck|Film"}}, "Later": 7}
        """;

    /// <summary>The earlier app installed, with its data beside the new one's.</summary>
    private static (InstallTests.Rig Rig, SetupPlaces New, string OldData) Old(bool installed = true)
    {
        var r = new InstallTests.Rig();
        var now = new SetupPlaces(Path.Combine(r.Root, "Programs"), Path.Combine(r.Root, "Start Menu"), Path.Combine(r.Root, "Local", "New"), r.Registry) { Id = "New", Title = "New App" };
        var old = now with { Id = EarlierApp.Id, Title = EarlierApp.Title };
        string data = Path.Combine(r.Root, "Local", EarlierApp.Id);
        InstallTests.Rig.Write(Path.Combine(data, "settings.json"), Settings.Replace("BaseDeck", EarlierApp.Title));
        InstallTests.Rig.Write(Path.Combine(data, "my-presets", "Mine.json"), """{"name":"Mine","gains":[1,0,0,0,0,0,0,0,0,0]}""");
        InstallTests.Rig.Write(Path.Combine(data, "headset-before-12E0.json"), """{"Taken":"2026-01-02T03:04:05"}""");
        InstallTests.Rig.Write(Path.Combine(data, "error.log"), "old");
        InstallTests.Rig.Write(Path.Combine(data, "other", "x.json"), "{}");
        if (installed) Setup.Install(Program(r.Root, EarlierApp.Id), old, "1.0", new(old.Programs, StartMenu: true, Desktop: false, WithWindows: false));
        return (r, now, data);
    }

    private static string Program(string root, string id)
    {
        string folder = Path.Combine(root, "unpacked-" + id);
        foreach (var f in new[] { id + ".exe", id + ".dll", "shared.dll" }) InstallTests.Rig.Write(Path.Combine(folder, f), id);
        File.WriteAllLines(Path.Combine(folder, id + ".files"), [id + ".exe", id + ".dll", "shared.dll"]);
        return folder;
    }

    private static string Run(string exe) => $"\"{exe}\" --minimized";

    [Test] static void SettingsPresetsAndBackupAreTakenOverOnce()
    {
        var (r, now, oldData) = Old(installed: false);
        using var _ = r;
        Check.True(EarlierApp.TakeOver(oldData, now.Data, "New App"), "taken over");
        Check.Equal("headset-before-12E0.json,my-presets\\Mine.json,settings.json", string.Join(",", Directory.GetFiles(now.Data, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(now.Data, f)).Order()));
        var s = JsonNode.Parse(File.ReadAllText(Path.Combine(now.Data, "settings.json")))!;
        Check.Equal("New App|Balanced,My presets|Mine", string.Join(",", s["Favorites"]!.AsArray().Select(x => (string)x!)), "favourites follow the new name");
        Check.True((string)s["LastPresetKey"]! == "New App|Balanced" && (string)s["Apps"]!["game.exe"]!["Preset"]! == "New App|Film" && !(bool)s["VolumeBridge"]! && (int)s["Later"]! == 7, "all settings");
        Check.True(File.Exists(Path.Combine(oldData, "settings.json")) && File.ReadAllText(Path.Combine(oldData, "settings.json")).Contains(EarlierApp.Title + "|"), "the old files are untouched");
        File.Delete(Path.Combine(now.Data, "my-presets", "Mine.json"));
        Check.True(!EarlierApp.TakeOver(oldData, now.Data, "New App") && !File.Exists(Path.Combine(now.Data, "my-presets", "Mine.json")), "only at the first start");
    }

    [Test] static void WhatStillHasToBePutBackIsTakenOverToo()
    {
        // After a crash there are notes for the next start: volumes and a sound to restore, a screen to turn on again.
        var (r, now, oldData) = Old(installed: false);
        using var _ = r;
        foreach (var note in new[] { "mix.json", "screen-is-off" }) InstallTests.Rig.Write(Path.Combine(oldData, note), "{}");
        Check.True(EarlierApp.TakeOver(oldData, now.Data), "taken over");
        Check.True(File.Exists(Path.Combine(now.Data, "mix.json")) && File.Exists(Path.Combine(now.Data, "screen-is-off")) && !File.Exists(Path.Combine(now.Data, "error.log")), "with the notes, without the log");
        // A copy for later is another matter: by then they would be wrong.
        Check.True(!UserFiles.In(now.Data).Any(f => f is "mix.json" or "screen-is-off"), "not in a saved copy");
    }

    [Test] static void AnotherProgramsFolderIsNotTakenOver()
    {
        using var r = new InstallTests.Rig();
        string from = Path.Combine(r.Root, "other"), to = Path.Combine(r.Root, "new");
        Check.True(!EarlierApp.TakeOver(from, to), "no folder");
        InstallTests.Rig.Write(Path.Combine(from, "settings.json"), """{"theme":"dark"}""");
        InstallTests.Rig.Write(Path.Combine(from, "headset-before-12E0.json"), """{"Taken":"2026-01-02T03:04:05"}""");
        Check.True(!EarlierApp.TakeOver(from, to) && !Directory.Exists(to), "someone else's settings");
        File.WriteAllText(Path.Combine(from, "settings.json"), "not json");
        Check.True(EarlierApp.TakeOver(from, to) && File.Exists(Path.Combine(to, "headset-before-12E0.json")), "ours, with damaged settings: the backup is what counts");
    }

    [Test] static void TheInstalledEarlierAppIsReplaced()
    {
        var (r, now, oldData) = Old();
        using var _ = r;
        var old = now with { Id = EarlierApp.Id, Title = EarlierApp.Title };
        r.Registry.Set(Setup.RunKey, old.Id, Run(old.Exe));
        r.Registry.Set(Setup.ApprovedKey, old.Id, new byte[] { 3, 0 });
        Setup.Install(Program(r.Root, now.Id), now, "1.1.0");
        Check.True(SetupChoices.Now(now) is { StartMenu: true, WithWindows: true }, "the new one is offered with what the old one had");
        Check.Equal(null, EarlierApp.Replace(now), "left behind");
        Check.Equal("New", string.Join(",", Directory.GetDirectories(now.Programs).Select(Path.GetFileName)), "programs");
        Check.Equal("New App.lnk", string.Join(",", Directory.GetFiles(now.StartMenu).Select(Path.GetFileName)), "Start menu");
        Check.Equal(Run(now.Exe), r.Registry.Get(Setup.RunKey, now.Id) as string, "starts at sign-in like the old one");
        Check.True(r.Registry.Get(Setup.ApprovedKey, now.Id) is byte[] and [3, 0], "but is still turned off in Task Manager");
        Check.True(!r.Registry.Values.Keys.Any(k => k.EndsWith("|" + old.Id) || k.Contains(old.UninstallKey)), "no trace in the registry");
        Check.Equal("New App", (string)r.Registry.Get(now.UninstallKey, "DisplayName")!);
        Check.True(File.Exists(Path.Combine(oldData, "settings.json")), "its data stays");
        Check.Equal(null, EarlierApp.Replace(now), "again: nothing to do");
        Check.Equal(0, Setup.Uninstall(now, r.Trash, false).Count);
        Check.True(r.Registry.Values.Count == 0 && !Directory.Exists(now.Target), "the new one goes completely too");
    }

    [Test] static void AnUnpackedEarlierAppStopsStartingAtSignIn()
    {
        var (r, now, oldData) = Old(installed: false);
        using var _ = r;
        r.Registry.Set(Setup.RunKey, EarlierApp.Id, Run(@"D:\Tools\" + EarlierApp.Id + ".exe"));
        EarlierApp.Replace(now);
        Check.True(r.Registry.Get(Setup.RunKey, EarlierApp.Id) == null && (string)r.Registry.Get(Setup.RunKey, now.Id)! == Run(now.Exe), "moved to the new one");
    }

    [Test] static void AnotherProgramOfTheSameNameIsLeftAlone()
    {
        var (r, now, oldData) = Old(installed: false);
        using var _ = r;
        var old = now with { Id = EarlierApp.Id, Title = EarlierApp.Title };
        InstallTests.Rig.Write(old.Exe, "someone else's");
        r.Registry.Set(old.UninstallKey, "UninstallString", @"""D:\Other\unins000.exe""");
        r.Registry.Set(Setup.RunKey, old.Id, @"D:\Other\" + old.Id + ".exe /tray");
        int before = r.Registry.Values.Count;
        EarlierApp.Replace(now);
        Check.True(File.Exists(old.Exe) && r.Registry.Values.Count == before, "untouched, with its own way of starting");
        Directory.Delete(oldData, true);
        r.Registry.Set(Setup.RunKey, old.Id, Run(@"D:\Other\" + old.Id + ".exe"));
        EarlierApp.Replace(now);
        Check.True(r.Registry.Get(Setup.RunKey, old.Id) != null, "nothing here says that it is ours");
    }

    [Test] static void FilesOfTheUserInTheOldFolderAreReported()
    {
        var (r, now, _) = Old();
        using var _2 = r;
        var old = now with { Id = EarlierApp.Id, Title = EarlierApp.Title };
        InstallTests.Rig.Write(Path.Combine(old.Target, "notes.txt"), "mine");
        Check.Equal(old.Target, EarlierApp.Replace(now));
        Check.True(File.Exists(Path.Combine(old.Target, "notes.txt")) && !File.Exists(old.Exe), "only the program is gone");
    }

    [Test] static void WithTheSameNameNothingHappens()
    {
        var (r, now, _) = Old();
        using var _2 = r;
        var same = now with { Id = EarlierApp.Id, Title = EarlierApp.Title };
        int values = r.Registry.Values.Count;
        EarlierApp.Replace(same);
        Check.True(File.Exists(same.Exe) && r.Registry.Values.Count == values, "an update of itself");
        Check.Equal(EarlierApp.IsRenamed, AppEnv.Id != EarlierApp.Id);
    }

    [Test] static async Task TheEarlierAppAndThisOneNeverRunTogether()
    {
        string name = $"New.Tests.{Guid.NewGuid():N}", earlier = $"Old.Tests.{Guid.NewGuid():N}";
        int shown = 0;
        // Each start is a thread of its own here: a mutex belongs to the thread that took it.
        Task<(SingleInstance.Result Result, SingleInstance? Held)> Start(string me, string? old) => Task.Factory.StartNew(() =>
            (SingleInstance.Claim(me, true, () => Interlocked.Increment(ref shown), () => { }, out var held, old), held), TaskCreationOptions.LongRunning);

        var first = await Start(earlier, null);
        var refused = await Start(name, earlier);
        Check.True(refused is { Result: SingleInstance.Result.EarlierRuns, Held: null }, "noticed");
        await Task.Delay(100);
        Check.Equal(0, shown, "the earlier one keeps its window to itself: there is a question first");
        first.Held!.Dispose();

        var now = await Start(name, earlier);
        Check.Equal(SingleInstance.Result.First, now.Result, "after it was closed");
        Check.Equal(SingleInstance.Result.OtherShown, (await Start(earlier, null)).Result, "the earlier one can't start now");
        await Check.Eventually(() => shown == 1, "it shows this one instead");
        now.Held!.Dispose();
        var again = await Start(earlier, null);
        Check.Equal(SingleInstance.Result.First, again.Result, "both names are free again");
        again.Held!.Dispose();
    }

    [Test] static async Task StartingAtSignInIsOnlyForOneOfThem()
    {
        var reg = new InstallTests.FakeRegistry();
        const string exe = @"C:\Apps\New.exe";
        var start = new RunKeyStart(reg, exe);
        Check.Equal((false, null), await start.ReadAsync(), "off");
        await start.SetAsync(true);
        Check.Equal(Run(exe), reg.Get(Setup.RunKey, AppEnv.Id) as string);
        Check.Equal((true, null), await start.ReadAsync(), "on");
        if (EarlierApp.IsRenamed)
        {
            reg.Set(Setup.RunKey, EarlierApp.Id, Run(@"D:\" + EarlierApp.Id + ".exe"));
            Check.True((await start.ReadAsync()).Note!.Contains(EarlierApp.Title), "the user is told");
            await start.SetAsync(true);
            Check.Equal(null, reg.Get(Setup.RunKey, EarlierApp.Id), "the earlier one's entry");
        }
        await start.SetAsync(false);
        Check.Equal(0, reg.Values.Count, "values left");
    }
}

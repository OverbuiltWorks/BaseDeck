using System.IO;
using System.Windows.Controls;
using BaseDeck.Device;
using BaseDeck.Eq;
using BaseDeck.Games;
using BaseDeck.Presets;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Profiles per game: which program is which game, when it is over, and what the headset is set to.</summary>
internal static class GameTests
{
    // ---- Which game is it --------------------------------------------------------------------------

    private static RunningProgram At(string path, string? package = null, int pid = 7) => new(pid, Path.GetFileName(path), path, package);
    private static GameProfile Game(string name, string path, string? package = null) => new() { Name = name, Path = path, Package = package };

    [Test] static void ASteamShortcutLeadsToTheGamesFolder()
    {
        string steam = Directory.CreateTempSubdirectory("BaseDeck-steam-").FullName, library = Path.Combine(steam, "Other library"), apps = Path.Combine(library, "steamapps");
        try
        {
            Directory.CreateDirectory(Path.Combine(apps, "common", "Fish Game", "bin"));
            Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
            File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $"\"libraryfolders\" {{ \"1\" {{ \"path\"\t\t\"{library.Replace(@"\", @"\\")}\" }} }}");
            File.WriteAllText(Path.Combine(apps, "appmanifest_42.acf"), "\"AppState\" { \"appid\" \"42\" \"name\" \"How to Fish™\" \"installdir\" \"Fish Game\" }");
            string url = Path.Combine(steam, "Fish.url"), gone = Path.Combine(steam, "Gone.url"), web = Path.Combine(steam, "Web.url");
            File.WriteAllText(url, "[InternetShortcut]\r\nURL=steam://rungameid/42\r\n");
            File.WriteAllText(gone, "[InternetShortcut]\r\nURL=steam://rungameid/43\r\n");
            File.WriteAllText(web, "[InternetShortcut]\r\nURL=https://example.org/42\r\n");
            var found = GameShortcut.Follow(url, steam)!.Value;
            Check.Equal("How to Fish", found.Name, "name");
            var game = new GameProfile { Name = found.Name!, Path = found.Path };
            var running = new RunningProgram(1, "other.exe", Path.Combine(apps, "common", "Fish Game", "bin", "other.exe"));
            Check.True(GameMatch.Find([game], running) == game, "whatever its program is called and wherever it lies");
            Check.True(GameShortcut.Follow(gone, steam) == null && GameShortcut.Follow(web, steam) == null && GameShortcut.Follow(url, null) == null, "nothing to follow");
        }
        finally { Directory.Delete(steam, recursive: true); }
    }

    [Test] static void AGameIsFoundAgainAfterItWasMoved()
    {
        var halo = Game("A", @"D:\Steam\steamapps\common\Alpha\Binaries\Win64\Alpha-Win64-Shipping.exe");
        GameProfile? Is(string path) => GameMatch.Find([halo], At(path));
        Check.True(Is(@"d:\steam\STEAMAPPS\common\Alpha\Binaries\Win64\alpha-win64-shipping.exe") == halo, "the same file, however it is written");
        Check.True(Is(@"E:\SteamLibrary\steamapps\common\Alpha\Binaries\Win64\Alpha-Win64-Shipping.exe") == halo, "on another drive");
        Check.True(Is(@"E:\SteamLibrary\steamapps\common\Beta\Binaries\Win64\Alpha-Win64-Shipping.exe") == null, "the same name in another game's folder");
        Check.True(Is(@"C:\Windows\notepad.exe") == null, "something else");
        var moved = At(@"E:\Games\Alpha\Binaries\Win64\Alpha-Win64-Shipping.exe");
        Check.True(GameMatch.Learn(halo, moved) && halo.Path == moved.Path && !GameMatch.Learn(halo, moved), "remembered once");
    }

    [Test] static void ProgramsWithTheSameNameAreToldApartByTheirFolder()
    {
        var a = Game("A", @"D:\A\bin\game.exe");
        var b = Game("B", @"D:\B\bin\game.exe");
        Check.True(GameMatch.Find([a, b], At(@"D:\B\bin\game.exe")) == b, "B");
        Check.True(GameMatch.Find([a, b], At(@"F:\old\A\bin\game.exe")) == a, "A, moved");
        Check.True(GameMatch.Find([a, b], At(@"D:\C\bin\game.exe")) == null, "\"bin\" alone says nothing");
        // Protected: Windows tells only the name of the file.
        Check.True(GameMatch.Find([a, b], new RunningProgram(1, "game.exe")) == null, "either of them");
        Check.True(GameMatch.Find([a], new RunningProgram(1, "GAME.EXE")) == a, "the only one");
    }

    [Test] static void AStoreGameKeepsItsProfileAfterAnUpdate()
    {
        const string family = "Studio.Game_8wekyb3d8bbwe";
        var old = @"C:\Program Files\WindowsApps\Studio.Game_1.2.3.0_x64__8wekyb3d8bbwe\Game.exe";
        var now = @"C:\Program Files\WindowsApps\Studio.Game_1.9.0.0_x64__8wekyb3d8bbwe\Game.exe";
        Check.Equal(family, GameMatch.FamilyOf(old));
        Check.Equal(null, GameMatch.FamilyOf(@"C:\XboxGames\Game\Content\Game.exe"));
        var g = Game("G", old, family);
        Check.True(GameMatch.Find([g], At(now, family)) == g, "the new version");
        Check.True(GameMatch.Find([g], At(now, "Other_1")) == null, "another package");
        // Added by its file, so the package isn't known yet.
        var x = Game("X", @"C:\XboxGames\X\Content\X.exe");
        Check.True(GameMatch.Find([x], At(x.Path, "Studio.X_1")) == x && GameMatch.Learn(x, At(x.Path, "Studio.X_1")) && x.Package == "Studio.X_1", "learned");
    }

    [Test] static void ALauncherLeadsToTheGameItStarts()
    {
        var g = Game("G", @"D:\Steam\steamapps\common\Gamma\Gamma.exe");
        Check.True(GameMatch.Find([g], At(@"D:\Steam\steamapps\common\Gamma\GProject\Binaries\Win64\GP-Win64-Shipping.exe")) == g, "below its folder");
        var inner = Game("I", @"D:\Steam\steamapps\common\Gamma\Extra\Extra.exe");
        Check.True(GameMatch.Find([g, inner], At(@"D:\Steam\steamapps\common\Gamma\Extra\bin\e.exe")) == inner, "the nearest one");
        inner.On = false;
        Check.True(GameMatch.Find([g, inner], At(inner.Path)) == null, "one that is switched off stays off");
        Check.True(GameMatch.Find([Game("S", @"D:\Steam\steam.exe")], At(g.Path)) == null, "a shop's program isn't every game in it");
        Check.True(GameMatch.Find([Game("O", @"D:\Games\Old.exe")], At(@"D:\Games\New\New.exe")) == null, "a folder full of games");
        var r = Game("R", @"D:\Programs\R\Versions\version-1a2b3c\RPlayer.exe");
        Check.True(GameMatch.Find([r], At(@"D:\Programs\R\Versions\version-9f8e7d\RPlayer.exe")) == r, "a folder per version");
    }

    [Test] static void ProgramsGetSensibleNames()
    {
        Check.Equal("Nice Game", GameName.Of("Nice Game™", "x", "Window", @"C:\a\ng.exe"));
        Check.Equal("Nice Game", GameName.Of("BootstrapPackagedGame", "", "Nice Game  ", @"C:\a\ng.exe"));
        Check.Equal("Half a Life", GameName.Of("hl2", "hl2", "Half a Life", @"C:\a\hl2.exe"));
        Check.Equal("The Product", GameName.Of(null, "The Product", "", @"C:\a\ng.exe"));
        Check.Equal("Omega", GameName.Of(null, null, "", @"C:\a\Omega-Win64-Shipping.exe"));
    }

    // ---- When does it begin, and when is it over ---------------------------------------------------

    private static readonly DateTime T0 = new(2030, 1, 1);
    private static readonly RunningProgram Browser = At(@"C:\Programs\Browser\browser.exe", pid: 90), Us = new(1, "BaseDeck.exe") { Own = true };

    /// <summary>The switch with a clock that is turned by hand.</summary>
    private sealed class Play(params GameProfile[] games)
    {
        public readonly GameSwitch Switch = new(GameTimes.Default);
        public readonly HashSet<int> Closed = new();
        public DateTime Now = T0;
        public TimeSpan? Next;
        public Play See(RunningProgram? p, double seconds = 0)
        {
            Next = Switch.Step(Now, p, x => !Closed.Contains(x.Pid), games);
            // As the timer would: look again whenever it asked for it.
            for (var end = Now.AddSeconds(seconds); Next is { } n && Now + n <= end;) { Now += n; Next = Switch.Step(Now, p, x => !Closed.Contains(x.Pid), games); }
            return this;
        }
    }

    private static readonly RunningProgram ProgA = At(@"D:\A\a.exe", pid: 10), ProgB = At(@"D:\B\b.exe", pid: 20);

    [Test] static void SwitchingAwayForAWhileIsNotTheEndOfTheGame()
    {
        var a = Game("A", ProgA.Path!);
        var p = new Play(a);
        p.See(ProgA);
        Check.True(p.Switch.Active == null, "passing it with Alt+Tab does nothing");
        p.See(ProgA, 1);
        Check.True(p.Switch.Active == a && p.Next == null, "playing, and nothing to look for while it is in front");
        p.See(Browser, 290);
        Check.True(p.Switch.Active == a, "almost five minutes in a browser");
        p.See(ProgA, 1).See(Browser, 290);
        Check.True(p.Switch.Active == a, "back in between: counted from the start");
        p.See(Browser, 15);
        Check.True(p.Switch.Active == null && p.Next == null, "over after five minutes, and nothing to look for");
        p.See(ProgA, 1);
        Check.True(p.Switch.Active == a, "and on again");
    }

    [Test] static void BaseDecksOwnWindowDoesNotEndAGame()
    {
        var a = Game("A", ProgA.Path!);
        var p = new Play(a).See(ProgA, 1).See(Us, 3600);
        Check.True(p.Switch.Active == a, "an hour of adjusting the EQ");
        p.Closed.Add(ProgA.Pid);
        p.See(Us, 10);
        Check.True(p.Switch.Active == null, "but closing it does");
    }

    [Test] static void AGameThatClosesIsOverAfterAMoment()
    {
        var a = Game("A", ProgA.Path!);
        var p = new Play(a).See(ProgA, 1);
        p.Closed.Add(ProgA.Pid);
        p.See(Browser, 4);
        Check.True(p.Switch.Active == a, "a launcher may be opening the next program");
        var next = At(@"D:\A\real\a2.exe", pid: 11);
        p.See(next, 60);
        Check.True(p.Switch.Active == a, "it did");
        p.Closed.Add(next.Pid);
        p.See(Browser, 6);
        Check.True(p.Switch.Active == null, "over");
    }

    [Test] static void NothingInFrontIsLookedAtAgainButNotForEver()
    {
        var a = Game("A", ProgA.Path!);
        var p = new Play(a).See(null, 3600);
        Check.True(p.Next == null && p.Now < T0.AddMinutes(1), "stops looking on a lock screen");
        p.See(ProgA, 1).See(null, 100);
        Check.True(p.Switch.Active == a, "a game goes on behind it");
        p.See(null, 300);
        Check.True(p.Switch.Active == null, "for five minutes");
    }

    [Test] static void AGameSwitchedOffOrRemovedEndsAtOnce()
    {
        var a = Game("A", ProgA.Path!);
        var p = new Play(a).See(ProgA, 1);
        p.Switch.Paused = true;
        Check.True(p.Switch is { Active: not null, Playing: null }, "paused");
        a.On = false;
        p.See(ProgA, 1);
        Check.True(p.Switch is { Active: null, Paused: false }, "over");
    }

    // ---- What the headset is set to ----------------------------------------------------------------

    /// <summary>Two games and one that changes nothing.</summary>
    internal const string Settings = """
        {"TrayHintShown":true,"LastPreset":"Warm","LastPresetKey":"BaseDeck|Warm","Games":[
          {"Name":"Alpha","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Footsteps","Noise":0,"Sidetone":0},
          {"Name":"Beta","Path":"D:\\B\\b.exe","Preset":"BaseDeck|Deep bass"},
          {"Name":"Gone","Path":"D:\\G\\g.exe","Preset":"My presets|No such preset","PresetFile":"No such preset.json"},
          {"Name":"New","Path":"D:\\N\\n.exe"}]}
        """;
    internal static readonly GameTimes Quick = new(TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(50));
    private static byte[] Curve(string preset) => BuiltInPresets.All.First(p => p.Name == preset).Gains!.Select(HardwareEq.Encode).ToArray();
    internal static bool Plays(SimulatedStation s, string preset) => s.EqSlot == 4 && s.Eq.SequenceEqual(Curve(preset));

    private static Task Run(Func<WindowTests.Rig, SimulatedPrograms, Task> test, Action<WindowTests.Rig>? setup = null, string settings = Settings)
    {
        var programs = new SimulatedPrograms();
        return WindowTests.Run(settings, r => { r.Programs = programs; r.GameTimes = Quick; setup?.Invoke(r); }, async r =>
        {
            await r.Connected();
            await test(r, programs);
        });
    }

    private static async Task Settle() { await Task.Delay(700); await Ui.Idle(); }

    [Test] static Task AGameGetsItsSoundAndTheOwnOneComesBackExactly() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        // An EQ made by hand, just now, and not saved yet.
        w.SetBand(0, 7); w.SetBand(9, -3.5);
        await Check.Eventually(() => s.Eq[0] == 34 && s.Eq[9] == 13, "own EQ plays");
        var own = s.Eq;
        string title = w.PresetTitle.Text;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "the profile plays");
        Check.True(w.PresetTitle.Text == "Footsteps" && w.NcOff.IsChecked == true && w.St0.IsChecked == true && !w.UndoBtn.IsEnabled, "shown");
        Check.True(w.Notices.TextOf("game")?.Contains("Alpha: Footsteps, noise control off, sidetone off") == true, "said on the Headset page: " + w.Notices.TextOf("game"));
        Check.True(w.TrayText().Contains("Profile: Alpha") && w.TrayText().Length < 128, "and in the tray");
        await Task.Delay(3200); // longer than the pause before saving
        Check.Equal(0, s.Saves, "saves during the game, although the own EQ is still unsaved");
        p.Close(ProgA, Browser);
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && s.EqSlot == 4 && s.Noise == 2 && s.Sidetone == 1, "exactly as before");
        Check.True(w.PresetTitle.Text == title && w.EqValue(0) == 7 && w.UndoBtn.IsEnabled && !w.Notices.IsShown("game"), "on the screen too");
        await Check.Eventually(() => s.Saves == 1, "now the own EQ is saved", 6000);
        Check.True(s.Eq.SequenceEqual(own), "and nothing else");
        Check.True(!File.Exists(Path.Combine(AppEnv.DataDir, "before-game.json")), "nothing left over");
        Check.Equal("BaseDeck|Warm", AppSettings.Load().LastPresetKey, "last preset");
    });

    [Test] static Task AutomaticSwitchesAreNeverSaved() => Run(async (r, p) =>
    {
        var s = r.Station!;
        for (int i = 0; i < 3; i++)
        {
            p.Show(ProgA);
            await Check.Eventually(() => Plays(s, "Footsteps"), "game");
            p.Show(ProgB);
            await Check.Eventually(() => Plays(s, "Deep bass") && s.Noise == 2 && s.Sidetone == 1, "the next game, with the own noise control");
            p.Close(ProgA, ProgB);
            p.Close(ProgB, Browser);
            await Check.Eventually(() => s.Eq[0] == 24 && s.Eq[9] == 21, "own EQ");
        }
        await Task.Delay(3200);
        Check.Equal(0, s.Saves, "saves");
        Check.Equal(0, s.Written.Count(x => x.Payload[0] == StationProtocol.Save), "save commands");
    });

    [Test] static Task ABuiltInSoundModeComesBackWithTheCurveBehindIt() => Run(async (r, p) =>
    {
        var s = r.Station!;
        var before = s.Eq;
        Check.Equal(1, s.EqSlot);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.EqSlot == 1 && s.Eq.SequenceEqual(before) && r.Window.SmBass.IsChecked == true, "back");
    }, r => r.Station!.EqSlot = 1);

    [Test] static Task AProfileCanUseTheBaseStationsSounds() => Run(async (r, p) =>
    {
        var s = r.Station!;
        p.Show(ProgA);
        await Check.Eventually(() => s.EqSlot == 2 && r.Window.SmFocus.IsChecked == true, "Focus plays");
        Check.Equal(0, s.Written.Count(x => x.Payload[0] == StationProtocol.EqBands), "the own curve isn't touched");
        p.Show(ProgB);
        await Check.Eventually(() => s.EqSlot == 0, "Flat plays");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.EqSlot == 4, "back");
        Check.Equal(0, s.Written.Count(x => x.Payload[0] == StationProtocol.EqBands), "still");
    }, settings: """{"Games":[{"Name":"A","Path":"D:\\A\\a.exe","Preset":"Station|2"},{"Name":"B","Path":"D:\\B\\b.exe","Preset":"Station|0"}]}""");

    [Test] static Task AChangeByHandDuringAGameIsLeftAlone() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32 && w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "offered to keep it");
        p.Show(Us); await Settle();
        p.Show(ProgB); await Settle();
        Check.Equal(32, s.Eq[4], "not changed back");
        w.UndoBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => Plays(s, "Deep bass") && w.Notices.TextOf("game")?.StartsWith("Active profile") == true, "undone: the profile again");
        Check.True(!w.UndoBtn.IsEnabled, "undo ends at the profile");
        w.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32, "again");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.Eq.SequenceEqual(own), "own sound");
        await Task.Delay(2800);
        Check.Equal(0, s.Saves, "saves");
    });

    [Test] static Task AChangeByHandCanBeKeptForTheGame() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "offered");
        w.KeepForGame();
        await Ui.Idle();
        var beta = AppSettings.Load().Games[1];
        Check.True(beta is { Preset: "My presets|Beta", PresetFile: "Beta.json" }, "its own preset now: " + beta.Preset);
        Check.True(w.PresetTitle.Text == "Beta" && w.Notices.TextOf("game")!.Contains("Beta: Beta"), "and it is the profile: " + w.Notices.TextOf("game"));
        w.SetBand(4, 5);
        await Check.Eventually(() => s.Eq[4] == 30, "adjusted again");
        w.KeepForGame();
        Check.Equal(1, Directory.GetFiles(PresetLibrary.MineDir, "Beta*.json").Length, "the same preset, not another one");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.Eq[4] == 19, "own sound");
        p.Show(ProgB);
        await Check.Eventually(() => s.Eq[4] == 30, "kept");
        File.Delete(Path.Combine(PresetLibrary.MineDir, "Beta.json"));
    });

    [Test] static Task AChangeByHandCanBeKeptAfterTheGame() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.PresetList.SelectedItem = w.PresetList.Items.OfType<EqPreset>().First(x => x.Name == "Airy");
        await Check.Eventually(() => Plays(s, "Airy") && w.Notices.TextOf("game")?.StartsWith("You changed") == true, "another preset by hand");
        Check.Equal("BaseDeck|Warm", AppSettings.Load().LastPresetKey, "not the own one yet");
        w.KeepAfterGame();
        p.Close(ProgB, Browser);
        await Settle();
        Check.True(Plays(s, "Airy") && w.PresetTitle.Text == "Airy" && AppSettings.Load().LastPresetKey == "BaseDeck|Airy", "stays");
        Check.True(w.UndoBtn.IsEnabled, "and can be undone");
        await Check.Eventually(() => s.Saves == 1, "saved once, because the user chose it", 6000);
    });

    [Test] static Task NoiseControlChangedByHandStaysAfterTheGame() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgA);
        await Check.Eventually(() => s.Noise == 0 && s.Sidetone == 0, "game");
        await Task.Delay(1100); // an event right after an own change is taken for its echo
        s.Noise = 1;
        s.Push(0xBD, 1); // the button on the headset
        await Check.Eventually(() => w.Notices.TextOf("game")?.StartsWith("You changed the noise control") == true, "noticed");
        p.Close(ProgA, Browser);
        await Check.Eventually(() => s.Sidetone == 1, "sidetone is back");
        await Settle();
        Check.Equal(1, s.Noise, "noise control stays");
    });

    [Test] static Task PausingBringsTheOwnSoundBackUntilTheGameIsOver() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        System.Windows.Forms.ToolStripMenuItem Item() { w.FillTrayMenu(menu.Items); return menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Single(i => i.Text == "Profile for Beta"); }
        Check.True(Item().Checked, "ticked in the tray menu");
        Item().PerformClick();
        await Check.Eventually(() => s.Eq[0] == 24 && !Item().Checked && w.Notices.TextOf("game")!.Contains("paused"), "own sound");
        Item().PerformClick();
        await Check.Eventually(() => Plays(s, "Deep bass"), "resumed");
        w.PauseGame(true);
        await Check.Eventually(() => s.Eq[0] == 24, "paused");
        p.Close(ProgB, Browser);
        await Settle();
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "plays again the next time");
    });

    [Test] static Task AGameThatClosesWhileTheHeadsetIsOff() => Run(async (r, p) =>
    {
        var s = r.Station!;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "game");
        s.HeadsetOn = false;
        s.Push(0xB7, 6, 8, 1);
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "off");
        p.Close(ProgA, Browser);
        await Check.Eventually(() => s.Eq[0] == 24, "the EQ is the base station's, so it is back at once");
        Check.Equal(0, s.Noise, "the headset can't be asked now");
        s.HeadsetOn = true;
        s.Push(0xB7, 6, 8, 8);
        await Check.Eventually(() => s.Noise == 2 && s.Sidetone == 1, "back when it is on again", 8000);
        await Task.Delay(2800);
        Check.Equal(0, s.Saves, "saves");
    });

    [Test] static Task AHeadsetSwitchedOnDuringTheGameGetsTheRest() => Run(async (r, p) =>
    {
        var s = r.Station!;
        s.HeadsetOn = false;
        s.Push(0xB7, 6, 8, 1);
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "off");
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps"), "the EQ");
        Check.True(r.Window.Notices.TextOf("game")!.Contains("once the headset is on"), "said so");
        Check.Equal(2, s.Noise, "noise control waits");
        s.HeadsetOn = true;
        s.Push(0xB7, 6, 8, 8);
        await Check.Eventually(() => s.Noise == 0 && s.Sidetone == 0, "set", 8000);
        p.Close(ProgA, Browser);
        await Check.Eventually(() => s.Noise == 2 && s.Sidetone == 1, "and back");
    });

    [Test] static Task UnpluggingTheBaseStationDuringAGame() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32 && w.Notices.TextOf("game")!.StartsWith("You changed"), "changed by hand");
        // Without power it forgets what wasn't saved.
        s.Eq = own;
        s.Unplug();
        await Check.Eventually(() => s.Eq[4] == 32, "goes on where it was", 9000);
        r.Station = null;
        s.Eq = own;
        s.Unplug();
        await Check.Eventually(() => w.ConnText.Text == "Base station not found", "gone");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => w.EqValue(4) == -0.5, "own EQ on the screen");
        int written = s.Written.Count(x => x.Payload[0] == StationProtocol.EqBands);
        r.Station = s;
        await r.Connected();
        await Settle();
        Check.True(s.Eq.SequenceEqual(own) && w.EqValue(4) == -0.5, "own EQ");
        Check.Equal(0, s.Saves, "saves");
    });

    [Test] static Task SleepAndClosingPutTheOwnSoundBackFirst() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "game");
        w.Pause("sleep", MainWindow.PauseReason.Sleep);
        Check.True(s.Eq.SequenceEqual(own) && s.Noise == 2 && s.Sidetone == 1, "before sleeping");
        await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "the game goes on", 9000);
        w.LedSlider.Value = 3; // something of the user's, to be saved
        await Check.Eventually(() => s.MicLed == 3, "light");
        w.ForceClose();
        Check.True(s.Eq.SequenceEqual(own) && s.Noise == 2 && s.Sidetone == 1 && s.Saves == 1, $"before closing, and only then saved: noise {s.Noise}, sidetone {s.Sidetone}, saves {s.Saves}, own EQ {s.Eq.SequenceEqual(own)}");
        Check.True(!File.Exists(Path.Combine(AppEnv.DataDir, "before-game.json")), "nothing left over");
    });

    [Test] static Task AChangeStillOnItsWayIsSavedAtExit() => Run((r, _) =>
    {
        r.Window.LedSlider.Value = 3;
        r.Window.ForceClose();
        Check.True(r.Station!.MicLed == 3 && r.Station.Saves == 1, $"light {r.Station.MicLed}, saves {r.Station.Saves}");
        return Task.CompletedTask;
    }, r => r.Station!.WriteMs = 100);

    [Test] static Task AfterACrashTheOwnSoundComesBack() => Ui.Run(async () =>
    {
        string file = Path.Combine(AppEnv.DataDir, "before-game.json"), left = "";
        SimulatedStation s = null!;
        byte[] own = [];
        await Run(async (r, p) =>
        {
            s = r.Station!;
            r.Window.SetBand(0, 7);
            await Check.Eventually(() => s.Eq[0] == 34, "own EQ");
            own = s.Eq;
            p.Show(ProgA);
            await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "game");
            await Ui.Idle();
            left = File.ReadAllText(file);
        });
        // As if the first one had never ended properly: the game's sound is in the base station, and the file is there.
        foreach (bool gone in new[] { false, true })
        {
            var next = new SimulatedStation { Eq = gone ? Curve("Film") : Curve("Footsteps"), Noise = gone ? 1 : 0, Sidetone = 0 };
            var l = gone ? left.Replace("\"Unsaved\":true", "\"Unsaved\":false") : left;
            await WindowTests.Run("{}", r => r.Station = next, async r =>
            {
                Check.True(!File.Exists(file), "clean start");
                r.Window.ForceClose();
                File.WriteAllText(file, l);
                r.Window = r.NewWindow();
                await r.Connected();
                if (gone) await Check.Eventually(() => !File.Exists(file), "dealt with");
                else await Check.Eventually(() => next.Eq.SequenceEqual(own) && next.Noise == 2 && next.Sidetone == 1, "back");
                await Settle();
                if (gone) Check.True(next.Eq.SequenceEqual(Curve("Film")) && next.Noise == 1, "what was set elsewhere meanwhile stays");
                else await Check.Eventually(() => next.Saves == 1 && next.Eq.SequenceEqual(own), "and what was unsaved is saved", 6000);
                Check.True(!File.Exists(file), "file gone");
            });
        }
    });

    [Test] static async Task ASessionThatCannotBeDeletedAtOnceDoesNotStay()
    {
        var file = Path.Combine(AppEnv.DataDir, "before-game.json");
        var s = new GameSession { ProductId = 0x12E0, Eq = new() { Gains = new double[10], Slot = 4 } };
        s.Save();
        var own = s.Eq;
        s.Eq = null;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) s.Save();
        Check.True(File.Exists(file), "in use");
        await Check.Eventually(() => !File.Exists(file), "or the old EQ would come back at the next start");
        s.Eq = own;
        s.Save();
        s.Eq = null;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) s.Save();
        s.Eq = own; // the next game
        s.Save();
        await Task.Delay(900);
        Check.True(File.Exists(file), "that one is needed");
        File.Delete(file);
        File.Delete(ErrorLog.FilePath);
    }

    /// <summary>Everything that is left if BaseDeck ends at this moment.</summary>
    private sealed record Moment(int Slot, string Eq, int Noise, int Sidetone, string? File);
    private static string SessionFile => Path.Combine(AppEnv.DataDir, "before-game.json");

    [Test] static Task EndingAtAnyMomentOfAGameBringsTheOwnSoundBack() => EndAtAnyMoment(4);
    [Test] static Task EndingAtAnyMomentOfAGameBringsTheBuiltInSoundBack() => EndAtAnyMoment(2);

    private static Task EndAtAnyMoment(int slot) => Ui.Run(async () =>
    {
        var fresh = new SimulatedStation();
        var own = new Moment(slot, Convert.ToHexString(fresh.Eq), fresh.Noise, fresh.Sidetone, null);
        var moments = new List<Moment>();
        await Run(async (r, p) =>
        {
            var s = r.Station!;
            using var stop = new CancellationTokenSource();
            var watch = Task.Run(async () =>
            {
                string? text = null;
                DateTime? read = null;
                while (!stop.IsCancellationRequested)
                {
                    // While it is open here the app can't replace it, so it is opened only once it has been left alone for a moment.
                    DateTime? written = File.Exists(SessionFile) ? File.GetLastWriteTimeUtc(SessionFile) : null;
                    if (written != read)
                    {
                        await Task.Delay(8);
                        if (written != (File.Exists(SessionFile) ? File.GetLastWriteTimeUtc(SessionFile) : null)) continue;
                        try { text = written != null ? File.ReadAllText(SessionFile) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                        read = written;
                    }
                    moments.Add(new(s.EqSlot, Convert.ToHexString(s.Eq), s.Noise, s.Sidetone, text));
                    await Task.Delay(1);
                }
            });
            p.Show(ProgA); await Settle();
            p.Show(ProgB); await Settle();
            r.Window.SetBand(4, 6); await Settle();
            p.Show(ProgA); await Settle();
            p.Close(ProgA, ProgB); p.Close(ProgB, Browser); await Settle();
            await Check.Eventually(() => !File.Exists(SessionFile), "own sound back", 20000);
            await Settle();
            stop.Cancel();
            await watch;
        }, r => { r.Station!.WriteMs = 25; r.Station.EqSlot = slot; });
        Check.Equal(own, moments[^1], "back at the end");
        var wrong = new List<string>();
        foreach (var m in moments.Distinct())
        {
            var next = new SimulatedStation { EqSlot = m.Slot, Eq = Convert.FromHexString(m.Eq), Noise = m.Noise, Sidetone = m.Sidetone };
            await Run(async (_, _) =>
            {
                for (int i = 0; i < 30 && File.Exists(SessionFile); i++) await Task.Delay(50);
                await Ui.Idle();
                var now = new Moment(next.EqSlot, Convert.ToHexString(next.Eq), next.Noise, next.Sidetone, File.Exists(SessionFile) ? File.ReadAllText(SessionFile) : null);
                if (now != own) wrong.Add($"left {m}, then {now}");
            }, r => { r.Station = next; r.BeforeStart = () => { if (m.File != null) File.WriteAllText(SessionFile, m.File); }; });
        }
        Check.Equal("", string.Join("\n", wrong), "moments that lose the own sound");
    });

    [Test] static Task AnotherGameWhileUnpluggedDoesNotLoseTheOwnEq() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32, "changed by hand");
        await Task.Delay(300);
        r.Station = null; s.Unplug();
        await Check.Eventually(() => w.ConnText.Text == "Base station not found", "gone");
        p.Close(ProgA, ProgB);
        await Settle();
        p.Close(ProgB, Browser);
        await Settle();
        r.Station = s;
        await r.Connected();
        await Check.Eventually(() => s.Eq.SequenceEqual(own), "the own EQ", 3000);
    });

    /// <summary>One failed write in a game: the headset still has the game's value, and the user's own comes back afterwards.</summary>
    [Test] static Task WhatCouldNotBeSetInAGameIsNotTakenForTheUsers() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgA);
        await Check.Eventually(() => s.Noise == 0 && s.Sidetone == 0, "game");
        await Task.Delay(300);
        s.FailCommand = StationProtocol.Sidetone;
        w.St2.IsChecked = true;
        await Check.Eventually(() => w.Notices.IsShown("write"), "failed");
        s.FailCommand = StationProtocol.Noise;
        w.NcTr.IsChecked = true;
        await Task.Delay(300);
        s.FailCommand = null;
        await Check.Eventually(() => w.St0.IsChecked == true && w.NcOff.IsChecked == true, "shown as it is");
        p.Close(ProgA, Browser);
        try { await Check.Eventually(() => s.Sidetone == 1 && s.Noise == 2, $"the own ones, not {s.Sidetone} and {s.Noise}"); }
        finally { File.Delete(ErrorLog.FilePath); }
    });

    /// <summary>A change that fails, and then the look at what the headset really has: that must not leave the game's sound on.</summary>
    [Test] static Task AFailedReadingInAGameIsMadeUpFor() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Sidetone == 0, "game");
        await Settle();
        s.FailWrites = true;
        w.GainLow.IsChecked = true;
        await Task.Delay(2500);
        s.FailWrites = false;
        p.Close(ProgA, Browser);
        await Settle();
        await w.PollBatteryAsync(); // as every 20 seconds
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && s.Sidetone == 1, "the own sound");
        File.Delete(ErrorLog.FilePath);
    });

    /// <summary>Clicked at the very moment the game's own value is about to go out.</summary>
    [Test] static Task WhatIsClickedJustAsAGameStartsIsTheUsersOwn() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        s.WriteMs = 100;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps"), "game");
        await Task.Delay(60); // noise control is on its way, and sidetone comes next
        w.St3.IsChecked = true;
        await Check.Eventually(() => s.Written.Any(x => x.Payload[0] == StationProtocol.Sidetone && x.Payload[1] == 3), "clicked");
        await Settle();
        p.Close(ProgA, Browser);
        await Check.Eventually(() => s.Sidetone == 3 && s.Noise == 2, "the one clicked, and the own noise control");
        Check.True(w.St3.IsChecked == true, "shown");
    });

    [Test] static Task WhatIsSetByHandInAGameIsSavedAtOnce() => Run(async (r, p) =>
    {
        var s = r.Station!;
        p.Show(ProgA);
        await Check.Eventually(() => s.Noise == 0, "game");
        await Task.Delay(300);
        r.Window.NcTr.IsChecked = true;
        await Check.Eventually(() => s.Saves == 1 && s.Noise == 1, "saved during the game", 9000);
        p.Close(ProgA, Browser);
        await Settle();
        Check.Equal(1, s.Noise, "stays");
    }, settings: """{"Games":[{"Name":"A","Path":"D:\\A\\a.exe","Noise":0}]}""");

    /// <summary>Its settings read as zero until it has told them: that isn't what the user had.</summary>
    [Test] static Task AGameWaitsUntilTheHeadsetHasToldItsSettings()
    {
        bool early = true;
        return Run(async (r, p) =>
        {
            var s = r.Station!;
            p.Show(ProgA);
            await Check.Eventually(() => Plays(s, "Footsteps"), "the EQ is the base station's");
            Check.Equal(2, s.Noise, "noise control waits");
            early = false;
            await Check.Eventually(() => s.Noise == 0 && s.Sidetone == 0, "then it is set", 8000);
            p.Close(ProgA, Browser);
            await Check.Eventually(() => s.Noise == 2 && s.Sidetone == 1, "and the own comes back");
        }, r => r.Station!.Corrupt = (op, x) => { if (early && op == StationProtocol.Status) x[0x08] = x[0x0A] = x[0x0B] = x[0x0C] = 0; return x; });
    }

    [Test] static void ASessionThatIsInUseForAMomentIsStillRead()
    {
        var file = Path.Combine(AppEnv.DataDir, "before-game.json");
        new GameSession { ProductId = 0x12E0, Eq = new() { Gains = new double[10], Slot = 4 } }.Save();
        var scanner = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        _ = Task.Delay(200).ContinueWith(_ => scanner.Dispose(), TaskScheduler.Default);
        Check.True(GameSession.Load() is { Eq.Slot: 4 }, "or the user's own EQ would be lost after a crash");
        File.Delete(file);
    }

    [Test] static Task ComparingDuringAGameAndBefore() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        await w.CompareAsync(true);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "the game ends the comparison");
        await w.CompareAsync(true);
        Check.True(s.EqSlot == 0 && w.Notices.TextOf("game")!.StartsWith("Active profile"), "comparing isn't a change");
        await w.CompareAsync(false);
        await Check.Eventually(() => Plays(s, "Deep bass"), "back to the profile");
        await w.CompareAsync(true);
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.EqSlot == 4 && s.Eq.SequenceEqual(own), "own EQ, not flat");
        Check.Equal("Hear it without EQ", (string)w.CompareBtn.Content);
        await Task.Delay(2800);
        Check.Equal(0, s.Saves, "saves");
    });

    [Test] static Task AMissingPresetLeavesTheSoundAloneAndSaysSo() => Run(async (r, p) =>
    {
        int before = r.Station!.Written.Count(x => !StationProtocol.IsQuery(x.Payload[0]));
        p.Show(At(@"D:\G\g.exe", pid: 30));
        await Check.Eventually(() => r.Window.Notices.TextOf("game")?.Contains("preset for Gone is missing") == true, "said so");
        await Settle();
        Check.Equal(before, r.Station.Written.Count(x => !StationProtocol.IsQuery(x.Payload[0])), "commands");
        r.Window.ShowPage(r.Window.TabGames);
        await Ui.Idle();
        Check.Equal("Preset missing. Choose another.", r.Window.PageGames.NoteOf(GamesOf(r)[2]));
    });

    private static List<GameProfile> GamesOf(WindowTests.Rig r) => r.Window.Games;

    [Test] static void ARenamedPresetIsFollowed()
    {
        var g = new GameProfile { Name = "G", Path = "x" };
        var mine = new EqPreset { Name = "Old", Category = "My presets", Source = PresetSource.Mine, Gains = new double[10], FilePath = @"C:\p\old.json" };
        g.Use(mine);
        var renamed = new EqPreset { Name = "New", Category = "My presets", Source = PresetSource.Mine, Gains = new double[10], FilePath = @"C:\p\old.json" };
        Check.Equal("New", GameSound.Of(g, [renamed])?.Name);
        Check.True(GameSound.FollowRenames([g], [renamed]) && g.Preset == "My presets|New" && !GameSound.FollowRenames([g], [renamed]), "remembered once");
        Check.True(GameSound.Of(g, []) == null, "deleted");
        g.Preset = "Station|4";
        Check.True(GameSound.Of(g, []) == null, "the Custom slot isn't a sound of its own");
    }

    [Test] static Task NothingRunsWithoutAGame() => Run(async (r, p) =>
    {
        await Task.Delay(500);
        Check.True(!p.Watching && p.Looks == 0, "not looking");
        var g = r.Window.AddGame(ProgB.Path!, "Beta");
        Check.True(p.Watching, "looking");
        r.Window.RemoveGame(g);
        Check.True(!p.Watching, "not any more");
        int looks = p.Looks;
        await Task.Delay(300);
        Check.Equal(looks, p.Looks, "looks");
    }, settings: "{}");

    /// <summary>Opens the blind comparison, does something while it is open, and closes it.</summary>
    internal static Task Compare(MainWindow w, Func<BlindWindow, Task> during) => w.BlindAsync(b =>
    {
        Ui.ShowOffScreen(b);
        var frame = new System.Windows.Threading.DispatcherFrame();
        Exception? failed = null;
        b.Dispatcher.InvokeAsync(async () => { try { await during(b); } catch (Exception e) { failed = e; } b.Close(); frame.Continue = false; });
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        if (failed != null) throw failed;
    });

    [Test] static Task AGameWaitsForABlindComparison() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        await Compare(w, async b =>
        {
            b.FirstBox.SelectedItem = b.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == "Airy");
            await b.StartAsync();
            await b.HearAsync(1); await b.HearAsync(2);
            var playing = s.Eq;
            p.Show(ProgA);
            await Settle();
            Check.True(s.Eq.SequenceEqual(playing), "the comparison isn't disturbed");
        });
        await Check.Eventually(() => Plays(s, "Footsteps"), "then the game gets its sound");
        p.Close(ProgA, Browser);
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && s.EqSlot == 4, "and afterwards the own one is back");
    });

    [Test] static Task SleepDuringABlindComparisonInAGame() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0, "game");
        await Compare(w, async b =>
        {
            b.FirstBox.SelectedItem = b.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == "Airy");
            await b.StartAsync();
            await b.HearAsync(1); await b.HearAsync(2);
            p.Close(ProgA, Browser);
            w.Pause("sleep", MainWindow.PauseReason.Sleep);
            Check.True(s.Eq.SequenceEqual(own), "the own sound is back before sleeping");
        });
        await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => w.ConnText.Text == "Connected" && AppSettings.Load().EqBeforeBlindTest == null, "awake", 9000);
        await Settle();
        Check.True(s.Eq.SequenceEqual(own) && s.EqSlot == 4 && s.Noise == 2, "and stays after waking up");
    });

    [Test] static Task ClosingDuringABlindComparisonLeavesTheOwnSound() => Run(async (r, _) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        w.LedSlider.Value = 3; // something is waiting to be saved
        await Compare(w, async b =>
        {
            b.FirstBox.SelectedItem = b.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == "Airy");
            await b.StartAsync();
            await b.HearAsync(1); await b.HearAsync(2);
            w.ForceClose();
        });
        Check.True(s.Eq.SequenceEqual(own) && s.MicLed == 3, "nothing that was only compared is left or saved");
    });

    [Test] static Task AHeadsetThatIsOnlyReadHasNoProfiles() => WindowTests.Run(Settings, r => { r.Station = null; r.Bus = new BaseDeck.Device.Models.SimulatedBus(BaseDeck.Device.Models.SimulatedHeadset.Demo("nova7")); r.Programs = new SimulatedPrograms { Front = ProgA, Open = [ProgA] }; r.GameTimes = Quick; }, async r =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabGames);
        await Check.Eventually(() => r.Window.PageGames.Now.TextOf("game")?.Contains("only reads the Arctis Nova 7") == true, "said on the page");
        r.Window.ShowPage(r.Window.TabHeadset);
        Check.True(!r.Window.Notices.IsShown("game"), "and only there");
    });

    [Test] static Task AReadOnlyBaseStationIsLeftAlone() => WindowTests.Run(Settings, r => { r.Programs = new SimulatedPrograms { Front = ProgA, Open = [ProgA] }; r.GameTimes = Quick; r.Station!.Corrupt = (op, x) => { if (op == 0xB0) x[6] = 0x77; return x; }; }, async r =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("model"), "read-only", 9000);
        r.Window.ShowPage(r.Window.TabGames);
        await Check.Eventually(() => r.Window.PageGames.Now.TextOf("game")?.Contains("can't change anything") == true, "said on the page");
        Check.True(!r.Window.Notices.IsShown("write"), "no failed attempts");
        Check.Equal(0, r.Station!.Written.Count(x => !StationProtocol.IsQuery(x.Payload[0])), "commands");
        File.Delete(ErrorLog.FilePath); // the odd layout is logged
    });

    [Test] static Task FailedWritesAreTriedAgainButNotForEver() => Run(async (r, p) =>
    {
        var s = r.Station!;
        var own = s.Eq;
        s.FailWrites = true;
        p.Show(ProgB);
        await Check.Eventually(() => r.Window.Notices.IsShown("write"), "shown");
        s.FailWrites = false;
        await Check.Eventually(() => Plays(s, "Deep bass"), "tried again", 9000);
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.Eq.SequenceEqual(own), "own EQ");
    });

    [Test] static Task PuttingTheOldHeadsetSettingsBackDuringAGame() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var first = s.Eq;
        w.SetBand(0, 7);
        await Check.Eventually(() => s.Eq[0] == 34, "own EQ");
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "game");
        await w.RestoreBackupAsync();
        await Settle();
        Check.True(s.Eq.SequenceEqual(first) && s.Noise == 2 && s.Sidetone == 1, "restored, and the game doesn't take it back");
        p.Close(ProgA, Browser);
        await Settle();
        Check.True(s.Eq.SequenceEqual(first), "also afterwards");
    });

    [Test] static Task AnEqThatIsNotKnownYetIsNotOverwritten() => Run(async (r, p) =>
    {
        var s = r.Station!;
        p.Show(ProgA);
        await Check.Eventually(() => r.Window.Notices.TextOf("game")?.Contains("waits until the headset") == true, "said so");
        Check.Equal(0, s.Written.Count(x => x.Payload[0] is StationProtocol.EqBands or StationProtocol.EqSlot), "EQ commands");
        s.Eq = Curve("Film");
        s.Push(0x31, 1, 24);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0, "plays once it is known", 8000);
        p.Close(ProgA, Browser);
        await Check.Eventually(() => Plays(s, "Film") && s.Noise == 2, "and back");
    }, r => r.Station!.Eq = new byte[10]);

    [Test] static Task DeletingThePresetDuringTheGameAndGgRunning() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        w.AddGame(@"D:\M\m.exe", "Mine").Use(w.PresetList.Items.OfType<EqPreset>().First(x => x.Name == "For a game"));
        p.Show(At(@"D:\M\m.exe", pid: 40));
        await Check.Eventually(() => s.Eq[0] == 26, "plays");
        w.DeleteMine(w.PresetList.Items.OfType<EqPreset>().First(x => x.Name == "For a game"));
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && w.Notices.TextOf("game")!.Contains("is missing"), "own EQ, and said why");
    }, r => { r.Gg = true; Directory.CreateDirectory(PresetLibrary.MineDir); PresetLibrary.SaveMine("For a game", [3, 0, 0, 0, 0, 0, 0, 0, 0, 0]); });

    // ---- Found in review ---------------------------------------------------------------------------

    [Test] static Task AGameThatComesUpWithoutBeingAnnouncedIsStillNoticed() => Run(async (r, p) =>
    {
        // Windows says that something changed, but the game is in front only a moment later.
        p.Show(Browser);
        await Ui.Idle();
        p.Open.Add(ProgB);
        p.Front = ProgB;
        await Check.Eventually(() => Plays(r.Station!, "Deep bass"), "plays");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => r.Station!.Eq[0] == 24, "own EQ");
        await Settle();
        int looks = p.Looks;
        await Task.Delay(500);
        Check.Equal(looks, p.Looks, "looks once more, not for ever");
    });

    [Test] static Task AnEqMadeDuringAGameIsNotLostWhenItCloses() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "made by hand");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.Eq[4] == 19 && w.Notices.TextOf("made")?.Contains("Beta") == true, "own sound, and the other one is offered");
        WindowTests.Press(w, "Keep it for Beta");
        Check.True(!w.Notices.IsShown("made") && s.Eq[4] == 19, "answered, and nothing changes now");
        p.Show(ProgB);
        await Check.Eventually(() => s.Eq[4] == 32 && s.Eq[0] == Curve("Deep bass")[0], "played the next time");
        p.Close(ProgB, Browser);
        await Check.Eventually(() => s.Eq[4] == 19, "own sound");
        await Settle();
        Check.True(!w.Notices.IsShown("made"), "nothing to offer");
        File.Delete(Path.Combine(PresetLibrary.MineDir, "Beta.json"));
    });

    [Test] static Task AnEqMadeDuringAGameIsAlsoOfferedAfterSleep() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "made by hand");
        w.Pause("sleep", MainWindow.PauseReason.Sleep);
        await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => Plays(s, "Deep bass"), "the profile again", 9000);
        Check.True(w.Notices.IsShown("made"), "offered");
        WindowTests.Press(w, "Keep it for Beta");
        await Check.Eventually(() => s.Eq[4] == 32, "and it plays");
        File.Delete(Path.Combine(PresetLibrary.MineDir, "Beta.json"));
    });

    [Test] static Task AnEqMadeDuringAGameIsStillOfferedAfterClosingBaseDeck() => Run(async (r, p) =>
    {
        var s = r.Station!;
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        r.Window.SetBand(4, 6);
        await Check.Eventually(() => r.Window.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "made by hand");
        r.Window.ForceClose();
        Check.Equal((byte)19, s.Eq[4], "own sound");
        p.Close(ProgB, Browser);
        r.Window = r.NewWindow();
        await r.Connected();
        Check.True(r.Window.Notices.TextOf("made")?.Contains("Beta") == true, "offered at the next start");
        WindowTests.Press(r.Window, "No");
        Check.True(!r.Window.Notices.IsShown("made") && AppSettings.Load().MadeInGame == null && AppSettings.Load().Games[1].Preset == "BaseDeck|Deep bass", "answered for good");
    });

    [Test] static Task WhatIsChangedAfterKeepingItIsAskedAboutAgain() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        w.SetBand(4, 6);
        await Check.Eventually(() => w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "made by hand");
        WindowTests.Press(w, "Keep it after the game too");
        Check.True(w.Notices.TextOf("game")?.Contains("will be restored") == false, "doesn't say that something else comes back: " + w.Notices.TextOf("game"));
        w.SetBand(4, 8);
        await Check.Eventually(() => s.Eq[4] == 36 && w.Notices.TextOf("game")?.Contains("then your normal sound will be restored") == true, "asked again");
        WindowTests.Press(w, "Keep it after the game too");
        p.Close(ProgB, Browser);
        await Settle();
        Check.Equal(36, s.Eq[4], "the last one stays");
    });

    [Test] static Task TheNextGameStartsFromItsOwnProfile() => Run(async (r, p) =>
    {
        // Two games with the same preset, and a change by hand in the first one.
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Film"), "first game");
        w.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32 && w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "made by hand");
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Film") && w.Notices.TextOf("game")?.StartsWith("Active profile for B") == true, "the second game's sound");
        Check.True(!w.UndoBtn.IsEnabled, "undo doesn't lead into the other game");
    }, settings: """{"Games":[{"Name":"A","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Film"},{"Name":"B","Path":"D:\\B\\b.exe","Preset":"BaseDeck|Film"}]}""");

    [Test] static Task SavingOverTheGamesPresetIsNotAChangeByHand() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        w.AddGame(@"D:\M\m.exe", "Mine").Use(w.PresetList.Items.OfType<EqPreset>().First(x => x.Name == "For a game"));
        p.Show(At(@"D:\M\m.exe", pid: 40));
        await Check.Eventually(() => s.Eq[0] == 26, "plays");
        w.SetBand(0, 5);
        await Check.Eventually(() => s.Eq[0] == 30 && w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "changed");
        PresetLibrary.SaveMine("For a game", [5, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        w.ReloadPresets();
        await Check.Eventually(() => w.Notices.TextOf("game")?.StartsWith("Active profile") == true, "that is the profile now");
        p.Close(At(@"D:\M\m.exe", pid: 40), Browser);
        await Check.Eventually(() => s.Eq[0] == 24, "own sound");
        Check.True(!w.Notices.IsShown("made"), "nothing to offer");
    }, r => { Directory.CreateDirectory(PresetLibrary.MineDir); PresetLibrary.SaveMine("For a game", [3, 0, 0, 0, 0, 0, 0, 0, 0, 0]); });

    [Test] static Task SleepRightAfterTheProfileWasSentDoesNotLoseIt() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgA);
        await Task.Run(() => { }); // from here the window doesn't get to hear that the command went out
        for (int i = 0; i < 200 && s.EqSlot == 4; i++) { if (s.EqSlot == 4) { System.Threading.Thread.Sleep(5); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); } }
        System.Threading.Thread.Sleep(60);
        w.Pause("sleep", MainWindow.PauseReason.Sleep);
        s.EqSlot = 4;
        await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => s.EqSlot == 2, "the profile plays after waking up", 9000);
    }, settings: """{"Games":[{"Name":"A","Path":"D:\\A\\a.exe","Preset":"Station|2"}]}""");

    [Test] static Task AGamesSoundThatCannotBePutBackYetIsNotSavedOnClosing() => Run(async (r, _) =>
    {
        var s = r.Station!;
        r.Window.ForceClose();
        // Left over from a crash, and the base station can't tell its EQ.
        File.WriteAllText(Path.Combine(AppEnv.DataDir, "before-game.json"), """{"ProductId":4832,"Eq":{"Slot":4,"Gains":[1,0,0,0,0,0,0,0,0,0],"Title":"x"},"SlotSet":4,"CurveSet":[2,0,0,0,0,0,0,0,0,0],"CurveWritten":true}""");
        s.Eq = new byte[10];
        r.Window = r.NewWindow();
        await r.Connected();
        r.Window.LedSlider.Value = 3;
        await Check.Eventually(() => s.MicLed == 3, "light");
        r.Window.ForceClose();
        Check.Equal(0, s.Saves, "saves");
        Check.True(File.Exists(Path.Combine(AppEnv.DataDir, "before-game.json")), "still to be put back");
    });

    [Test] static Task AnOwnSoundThatCouldNotBePutBackIsSaidAndTriedAgain() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var own = s.Eq;
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass"), "game");
        s.FailWrites = true;
        p.Close(ProgB, Browser);
        await Check.Eventually(() => w.Notices.TextOf("game")?.Contains("Couldn't restore your normal sound") == true, "said so: " + w.Notices.TextOf("game"));
        await Task.Delay(1500); // reading fails too, so nothing else comes along to start it again
        s.FailWrites = false;
        await w.PollBatteryAsync(); // every 20 seconds
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && !w.Notices.IsShown("game"), "own EQ", 8000);
    });

    [Test] static Task AFailedCommandDuringAGameKeepsTheProfilesName() => Run(async (r, p) =>
    {
        var (w, s) = (r.Window, r.Station!);
        p.Show(ProgB);
        await Check.Eventually(() => Plays(s, "Deep bass") && w.PresetTitle.Text == "Deep bass", "game");
        s.FailWrites = true;
        w.GainLow.IsChecked = true;
        await Check.Eventually(() => w.Notices.IsShown("write"), "failed");
        s.FailWrites = false;
        await Task.Delay(1800);
        Check.Equal("Deep bass", w.PresetTitle.Text);
    });

    // ---- The page, and the settings ----------------------------------------------------------------

    [Test] static Task TheListOfGamesIsEditedOnThePage() => Run(async (r, p) =>
    {
        var w = r.Window;
        w.ShowPage(w.TabGames);
        await Ui.Idle();
        Check.Equal(4, w.PageGames.Count);
        var beta = GamesOf(r)[1];
        p.Show(ProgB);
        await Check.Eventually(() => Plays(r.Station!, "Deep bass") && w.PageGames.NoteOf(beta) == "Active now" && w.PageGames.Now.IsShown("game") && !w.Notices.IsShown("game"), "playing, said on the page");
        var box = w.PageGames.EqBox(beta);
        box.SelectedItem = box.Items.Cast<object>().First(x => x.ToString() == "Film");
        await Check.Eventually(() => Plays(r.Station!, "Film"), "heard at once");
        Check.Equal("BaseDeck|Film", AppSettings.Load().Games[1].Preset);
        box.SelectedIndex = 0;
        await Check.Eventually(() => r.Station!.Eq[0] == 24, "\"Don't change\" gives the own EQ back");
        AccessTests.CheckControls(w, 20);

        var again = w.AddGame(@"d:\b\B.EXE", "Another name");
        Check.True(again == beta && w.PageGames.Count == 4 && w.Notices.TextOf("games")!.Contains("already"), "not twice");
        w.RemoveGame(beta);
        Check.True(AppSettings.Load().Games.Count == 3 && w.PageGames.Count == 3, "removed");
        WindowTests.Press(w, "Undo");
        Check.True(AppSettings.Load().Games[1].Name == "Beta" && w.PageGames.Count == 4, "and back in its place");
    });

    [Test] static Task AddingFromTheOpenPrograms() => Ui.Run(async () =>
    {
        var d = new GamePicker([new(ProgA, "Alpha", null), new(Browser with { Title = "News" }, "Browser", null)]);
        Ui.ShowOffScreen(d);
        await Ui.Idle();
        Check.True(d.Chosen?.Name == "Alpha" && d.Ok.IsEnabled, "the last used one is chosen");
        d.List.SelectedIndex = 1;
        Check.Equal("Browser", d.Chosen?.Name);
        AccessTests.CheckControls(d, 2);
        d.Close();
        d = new GamePicker([]);
        Check.True(d.Chosen == null && !d.Ok.IsEnabled, "nothing open");
    });

    [Test] static void GamesSurviveTheSettingsFile()
    {
        string file = Path.Combine(AppEnv.DataDir, "settings.json");
        var s = new AppSettings();
        s.Games.Add(new() { Name = "Ä \"game\"", Path = @"D:\A\a.exe", Package = "P_1", On = false, Preset = "My presets|X", PresetFile = "X.json", Noise = NoiseMode.Transparency, Sidetone = 2 });
        s.Save();
        var g = AppSettings.Load().Games.Single();
        Check.True(g is { Name: "Ä \"game\"", Path: @"D:\A\a.exe", Package: "P_1", On: false, Preset: "My presets|X", PresetFile: "X.json", Noise: NoiseMode.Transparency, Sidetone: 2 }, "the same");
        File.WriteAllText(file, """{"Favorites":["a|b"]}""");
        Check.True(AppSettings.Load() is { Games.Count: 0, Favorites.Count: 1 }, "a file from an older version");
        File.WriteAllText(file, """{"Games":[null,{"Name":"x"},{"Name":" ","Path":"D:\\Y\\y.exe","Noise":9,"Sidetone":7}]}""");
        Check.True(AppSettings.Load().Games is [{ Name: "y", Noise: null, Sidetone: null, On: true }], "nonsense is left out");
        File.WriteAllText(file, """{"Games":null}""");
        Check.Equal(0, AppSettings.Load().Games.Count);
        File.Delete(file);
    }

    // ---- Pictures ----------------------------------------------------------------------------------

    internal static async Task Shots(string folder)
    {
        async Task Shot(string name, Func<MainWindow, SimulatedPrograms, SimulatedStation, Task> prepare, string settings = Settings)
        {
            AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
            File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), settings);
            var (s, p) = (new SimulatedStation(), new SimulatedPrograms());
            var w = new MainWindow(new AppServices { OpenStation = s.Open, Audio = new Audio.SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, Programs = () => p, GameTimes = Quick });
            Ui.ShowOffScreen(w);
            if (name.Contains("small")) { w.Width = w.MinWidth; w.Height = w.MinHeight; }
            await Ui.Idle(1500);
            await prepare(w, p, s);
            await Ui.Idle(600);
            Ui.Save(w, Path.Combine(folder, name + ".png"));
            w.ForceClose();
        }
        await Shot("games-playing", (w, p, _) => { w.ShowPage(w.TabGames); p.Show(ProgA); return Task.CompletedTask; });
        await Shot("games-small", (w, p, _) => { w.ShowPage(w.TabGames); p.Show(ProgA); return Task.CompletedTask; });
        // The list of sounds, as it drops down. The real one would open on the screen.
        await Shot("games-sounds", (w, _, _) =>
        {
            var box = w.PageGames.EqBox(w.Games[0]);
            var list = new StackPanel { Margin = new(20) };
            foreach (var x in box.Items) list.Children.Add(new ComboBoxItem { Style = box.ItemContainerStyle, DataContext = x, Content = x });
            w.Content = new Grid { Children = { list } };
            return Task.CompletedTask;
        }, Settings.Replace("{\"TrayHintShown\":true", "{\"Favorites\":[\"BaseDeck|Film\"]"));
        await Shot("games-headset", (_, p, _) => { p.Show(ProgA); return Task.CompletedTask; });
        await Shot("games-changed", async (w, p, _) => { p.Show(ProgA); await Task.Delay(800); w.SetBand(4, 6); });
        await Shot("games-changed-small", async (w, p, _) => { p.Show(ProgA); await Task.Delay(800); w.SetBand(4, 6); });
        // For the README and the download page: made-up games.
        await Shot("games-list", (w, p, _) => { w.ShowPage(w.TabGames); p.Show(ProgA); return Task.CompletedTask; }, """
            {"WelcomeSeen":true,"TrayHintShown":true,"LastPreset":"Warm","LastPresetKey":"BaseDeck|Warm","Games":[
              {"Name":"Night Patrol","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Footsteps","Noise":2,"Sidetone":1},
              {"Name":"StarCourier","Path":"D:\\B\\b.exe","Preset":"BaseDeck|Deep bass","Noise":2},
              {"Name":"Harvest Lane","Path":"D:\\C\\c.exe","Preset":"BaseDeck|Warm","Noise":0}]}
            """);
        const string longName = "The Longest Name of a Game: Special Anniversary Edition";
        await Shot("games-long-small", async (w, p, _) => { p.Show(ProgA); await Task.Delay(800); w.SetBand(4, 6); }, Settings.Replace("\"Alpha\"", $"\"{longName}\""));
        await Shot("games-made-small", async (w, p, _) => { p.Show(ProgA); await Task.Delay(800); w.SetBand(4, 6); await Task.Delay(500); p.Close(ProgA, Browser); await Task.Delay(800); }, Settings.Replace("\"Alpha\"", $"\"{longName}\""));
        Theme.Force(BaseDeck.Tests.Shots.NightSky);
        await Shot("games-contrast", (w, p, _) => { w.ShowPage(w.TabGames); p.Show(ProgA); return Task.CompletedTask; });
        Theme.Force(null);
        var d = new GamePicker([new(ProgA, "Alpha", null), new(Browser with { Title = "News of the day" }, "Browser", null), new(ProgB, "Beta", null)]);
        Ui.ShowOffScreen(d);
        await Ui.Idle(200);
        Ui.Save(d, Path.Combine(folder, "games-pick.png"));
        d.Close();
    }
}

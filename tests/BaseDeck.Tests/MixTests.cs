using System.IO;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Game/chat mix, against a simulated volume mixer of Windows that remembers levels like the real one.</summary>
internal static class MixTests
{
    private const string Game = @"C:\Games\Game.exe", Discord = @"C:\Apps\Discord.exe", Player = @"C:\Apps\Player.exe";

    private sealed class Rig
    {
        public readonly SimulatedMix Windows = new();
        public readonly string File = Path.Combine(Directory.CreateTempSubdirectory("BaseDeck-mix-").FullName, "mix.json");
        public long Now = 100_000;
        public MixCore Core;
        public Rig() => Core = Start();
        /// <summary>BaseDeck starts (again). Without closing the one before, that one has crashed.</summary>
        public MixCore Start() => Core = new MixCore(Windows, new MixJournal(File), () => Now);
        public void Watch() => Check.True(Core.Watch(SimulatedMix.Headset), "output opened");
        public void Move(int position) { Core.Position = position; Core.Apply(); }
        /// <summary>A moment without anything happening.</summary>
        public void Quiet() { Now += 1500; Core.Settle(); }
        public MixApp App(string name) => Core.Apps().Single(a => a.Name == name);
    }

    // Half way: 1/3 of the volume, about 10 dB less.
    private const float Half = 1 / 3f;

    [Test] static void OnlyTheOtherSideGetsQuieter()
    {
        var r = new Rig();
        var (game, chat) = (r.Windows.Start(Game, level: 0.6f), r.Windows.Start(Discord, level: 0.9f));
        r.Watch();
        r.Move(50);
        Check.Near(0.6 * Half, game.Level, 0.001, "game");
        Check.Equal(0, chat.Written.Count, "writes to the chat program");
        r.Move(-50);
        Check.Equal(0.6f, game.Level, "game, exactly as it was");
        Check.Near(0.9 * Half, chat.Level, 0.001, "chat");
        r.Move(-100);
        Check.Equal(0f, chat.Level, "chat at the end");
        r.Move(0);
        Check.True(game.Level == 0.6f && chat.Level == 0.9f, "both as they were");
        Check.True(game.Written.Max() <= 0.6f && chat.Written.Max() <= 0.9f, "never louder than the user's level");
    }

    [Test] static void InTheMiddleNothingIsWritten()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Move(0); r.Core.Rescan(); r.Quiet(); r.Core.Close();
        Check.Equal(0, game.Written.Count, "writes");
        Check.True(!File.Exists(r.File), "no journal");
    }

    [Test] static void EverythingIsBackAfterClosing()
    {
        var r = new Rig();
        var (game, chat) = (r.Windows.Start(Game, level: 0.6f), r.Windows.Start(Discord));
        r.Watch(); r.Move(70); r.Move(-30);
        r.Core.Close();
        Check.True(game.Level == 0.6f && chat.Level == 1f, "levels");
        Check.True(!File.Exists(r.File), "journal gone");
    }

    [Test] static void EverythingIsBackAtTheStartAfterACrash()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Move(50); r.Quiet();
        Check.Near(0.2, game.Level, 0.001, "turned down");
        r.Start(); // the first one never closed
        Check.True(r.Core.IsOwed(SimulatedMix.Headset), "something is to be put back");
        r.Watch();
        Check.Equal(0.6f, game.Level, "back");
        r.Quiet();
        Check.True(!r.Core.IsOwed(SimulatedMix.Headset) && !File.Exists(r.File), "settled");
    }

    [Test] static void ACrashWhileTheSliderMovesIsUndoneToo()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch();
        r.Move(10); r.Move(30); r.Move(80); // no pause in which the exact levels would be written down
        r.Start().Watch(SimulatedMix.Headset);
        Check.Equal(0.6f, game.Level, "back");
    }

    [Test] static void AfterACrashAnotherLevelIsTheUsers()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Move(50); r.Quiet();
        r.Start();
        game.Change(0.35f); // while BaseDeck wasn't running
        int before = game.Written.Count;
        r.Watch();
        Check.True(game.Level == 0.35f && game.Written.Count == before, "left alone");
        r.Quiet();
        Check.True(!File.Exists(r.File), "and forgotten");
    }

    [Test] static void AProgramThatClosesWhileTurnedDownComesBackAtItsOwnLevel()
    {
        foreach (bool late in new[] { false, true }) // whether Windows keeps a level that is set after the program has closed
        {
            var r = new Rig();
            r.Windows.RemembersLate = late;
            var game = r.Windows.Start(Game, level: 0.6f);
            r.Watch(); r.Move(50); r.Quiet();
            game.End();
            r.Core.Rescan();
            r.Move(20); // meanwhile
            game = r.Windows.Start(Game);
            Check.Near(late ? 0.6 : 0.2, game.Level, 0.001, "what Windows remembers");
            r.Core.Rescan();
            Check.Near(0.6 * MixCore.Share(80), game.Level, 0.001, "mixed from the user's level, not from the lowered one");
            Check.Equal(60, r.App("Game").Percent, "shown");

            game.End();
            r.Core.Rescan();
            r.Move(0); r.Core.Close();
            Check.Equal(!late, new MixCore(r.Windows, new MixJournal(r.File), () => 0).IsOwed(SimulatedMix.Headset) && !late, "remembered on disk");
            r.Start();
            Check.True(r.Core.IsOwed(SimulatedMix.Headset), "still waited for after a restart");
            r.Watch();
            game = r.Windows.Start(Game);
            r.Core.Rescan();
            Check.Near(0.6, game.Level, 0.001, "back with the mix in the middle");
            r.Quiet();
            Check.True(!File.Exists(r.File), "nothing left to do");
        }
    }

    [Test] static void AProgramThatEndsJustBeforeBaseDeckIsStillOwedItsVolume()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.8f);
        r.Watch();
        r.Move(60);
        Check.True(game.Level < 0.5f, "turned down");
        game.End();
        r.Core.Close(); // before it has looked again
        r.Start();
        r.Watch();
        game = r.Windows.Start(Game);
        r.Core.Rescan();
        r.Core.Close();
        Check.Near(0.8, game.Level, 0.001, "its own volume");
    }

    /// <summary>
    /// Programs come and go, the headset is unplugged, BaseDeck crashes, and it doesn't always get to look in between.
    /// Nobody touches a program's own volume, so each must end as it was. A failure repeats exactly.
    /// </summary>
    [Test] static void ProgramsKeepTheirVolumeWhateverHappens()
    {
        for (int seed = 0; seed < 300; seed++) Chance(seed, 40);
    }

    private static void Chance(int seed, int events)
    {
        string[] paths = [Game, Discord, Player];
        float[] own = [0.8f, 0.9f, 0.45f];
        var c = new Random(seed);
        var r = new Rig { Windows = { Twice = c.Next(3) == 0, RemembersLate = c.Next(2) == 0 } };
        var story = new List<string> { $"seed {seed}, remembers late {r.Windows.RemembersLate}" };
        var open = paths.Select((p, i) => (SimulatedMix.Session?)r.Windows.Start(p, level: own[i])).ToArray();
        int position = 0;
        bool lost = false;
        void Look() // as the mixer does
        {
            r.Core.Position = position;
            if (lost) r.Core.Close();
            lost = false;
            if (r.Core.Endpoint != null) { r.Core.Rescan(); r.Core.Apply(); }
            if (position == 0 && !r.Core.IsOwed(SimulatedMix.Headset)) r.Core.Close();
            else if (r.Core.Endpoint == null) r.Core.Watch(SimulatedMix.Headset);
            if (r.Core.Due <= r.Now) r.Core.Settle();
        }
        for (int e = 0; e < events; e++)
        {
            int i = c.Next(3);
            void Do(string what, Action a) { story.Add(what); a(); }
            switch (c.Next(12))
            {
                case 0 or 1: int to = c.Next(-100, 101); Do($"mix {to}", () => position = to); break;
                case 2: Do("middle", () => position = 0); break;
                case 3 or 4 when open[i] != null: Do($"end {i}", () => { open[i]!.End(); open[i] = null; }); break;
                case 5 or 6 when open[i] == null: Do($"start {i}", () => open[i] = r.Windows.Start(paths[i])); break;
                case 7: Do("unplugged", () => lost = r.Windows.Gone = true); break;
                case 8: Do("plugged in", () => { r.Windows.Gone = false; lost = true; }); break;
                case 9: Do("crash", () => r.Start()); break;
                case 10: Do("wait", () => r.Now += c.Next(3000)); break;
                case 11: Do("quit and start", () => { r.Core.Close(); position = 0; r.Start(); }); break;
            }
            if (c.Next(3) != 0) { story.Add("  look: " + string.Join(' ', open.Select(x => x?.Level.ToString("0.000") ?? "-"))); Look(); }
        }
        story.Add("quiet");
        r.Windows.Gone = false;
        lost = true;
        position = 0;
        for (int i = 0; i < 3; i++) open[i] ??= r.Windows.Start(paths[i]);
        for (int i = 0; i < 4; i++) { Look(); r.Now += 2000; }
        for (int i = 0; i < 3; i++) Check.Near(own[i], open[i]!.Level, 0.011, $"{string.Join("\n", story)}\nvolume of program {i}");
    }

    [Test] static void AProgramRemovedFromThePcIsNotWaitedFor()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game);
        r.Watch(); r.Move(50); game.End(); r.Core.Rescan(); r.Core.Close();
        r.Windows.Uninstalled.Add(Game);
        Check.True(!r.Start().IsOwed(SimulatedMix.Headset), "forgotten");
    }

    [Test] static void TurningAProgramInWindowsWhileMixedIsItsNewLevel()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game);
        r.Watch(); r.Move(50);
        int before = game.Written.Count;
        game.Change(0.2f); // from 0.33
        r.Core.Apply();
        Check.Equal(before, game.Written.Count, "not set against the user");
        Check.Equal(60, r.App("Game").Percent, "own level");
        r.Move(0);
        Check.Near(0.6, game.Level, 0.001, "in the middle");
    }

    [Test] static void AProgramThatSetsItsOldLevelAgainDoesNotGetLouder()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.5f);
        r.Watch(); r.Move(50);
        game.Change(0.5f); // as some players do when a new track starts
        r.Core.Apply();
        Check.Near(0.5 * Half, game.Level, 0.001, "mixed again");
        r.Move(0);
        Check.Equal(0.5f, game.Level, "not louder than it ever was");
        r.Move(50);
        game.Change(0.6f); // above what the mix leaves: that level, not a share of it
        r.Core.Apply();
        r.Move(0);
        Check.Near(0.6, game.Level, 0.001, "its new level");
    }

    [Test] static void AProgramThatInsistsIsLeftAlone()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.8f);
        r.Watch();
        game.Reaction = _ => 0.8f; // whatever is set, it sets its own again
        r.Move(50);
        for (int i = 0; i < 20; i++) { r.Now += 100; r.Core.Apply(); }
        Check.True(game.Written.Count is > 1 and <= 5, $"{game.Written.Count} writes, then no more");
        Check.True(r.App("Game").SetsItsOwn, "said on the page");
        r.Move(80); r.Move(0);
        Check.True(game.Level == 0.8f && game.Written.Count <= 5, "its own level");
        r.Core.SetSide("game", MixSide.Game); // the user wants another try
        Check.True(!r.App("Game").SetsItsOwn, "tried again");
        r.Quiet();
        Check.True(!File.Exists(r.File), "nothing owed");
    }

    [Test] static void ThreeChangesInAnHourAreNotAFight()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game);
        r.Watch(); r.Move(50);
        for (int i = 0; i < 10; i++) { r.Now += 60_000; game.Change(1f); r.Core.Apply(); }
        Check.Near(Half, game.Level, 0.001, "still mixed");
    }

    [Test] static void AllTheWayDownAndBack()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.7f);
        r.Watch(); r.Move(100); r.Quiet();
        Check.Equal(0f, game.Level);
        game.Change(0.3f); // says nothing about the level the user wants in the middle
        r.Core.Apply();
        r.Move(0);
        Check.Equal(0.7f, game.Level, "back from nothing");
        r.Move(100); r.Quiet();
        r.Start().Watch(SimulatedMix.Headset);
        Check.Equal(0.7f, game.Level, "after a crash too");
    }

    [Test] static void EverySoundOfAProgramIsMixedOnceHoweverOftenItIsReported()
    {
        var r = new Rig();
        r.Windows.Twice = true;
        var first = r.Windows.Start(Game, level: 0.8f, stream: "{1}");
        var second = r.Windows.Start(Game, level: 0.4f, stream: "{2}");
        r.Watch(); r.Move(50); r.Core.Rescan(); r.Core.Rescan();
        Check.True(first.Written.Count == 1 && second.Written.Count == 1, "one write each");
        Check.Near(0.8 * Half, first.Level, 0.001); Check.Near(0.4 * Half, second.Level, 0.001);
        Check.True(r.Core.Apps().Count == 1 && r.App("Game").Percent == 80, "one line on the page");
        r.Move(0);
        Check.True(first.Level == 0.8f && second.Level == 0.4f, "each its own");
    }

    [Test] static void ASecondCopyThatStartsTurnedDownHasTheLevelOfTheFirst()
    {
        var r = new Rig();
        var first = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Move(50);
        var second = r.Windows.Start(Game); // Windows gives it 0.2
        r.Core.Rescan();
        Check.Near(0.2, second.Level, 0.001, "not turned down twice");
        r.Move(0);
        Check.Near(0.6, second.Level, 0.001); Check.Near(0.6, first.Level, 0.001);

        r.Move(50); r.Quiet();
        r.Start().Watch(SimulatedMix.Headset); // crash with both running
        Check.True(first.Level == 0.6f && Math.Abs(second.Level - 0.6f) < 0.001, "both back after a crash");
    }

    [Test] static void AProgramThatDoesNotAnswerAtFirstIsMixedLater()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        game.Silent = true;
        r.Watch(); r.Move(50);
        Check.Equal(0, r.Core.Apps().Count, "not listed yet");
        game.Silent = false;
        r.Core.Rescan();
        Check.Near(0.6 * Half, game.Level, 0.001, "mixed");
    }

    [Test] static void ProgramsClosedWhileTurnedDownAreNamed()
    {
        var r = new Rig();
        var (game, player) = (r.Windows.Start(Game, "My game", 0.6f), r.Windows.Start(Player, "My player"));
        r.Core.Chosen["player"] = MixSide.Off;
        r.Watch(); r.Move(50);
        Check.Equal(0, r.Core.ClosedWhileDown().Count, "all running");
        game.End(); player.End();
        r.Core.Rescan();
        Check.Equal("My game", string.Join(",", r.Core.ClosedWhileDown()), "only the one that was turned down");
        r.Move(0);
        Check.Equal(1, r.Core.ClosedWhileDown().Count, "also with the mix in the middle");
        r.Windows.Start(Game);
        r.Core.Rescan();
        Check.Equal(0, r.Core.ClosedWhileDown().Count, "back at its own level");
    }

    [Test] static void SystemSoundsSonarAndMuteAreNotTouched()
    {
        var r = new Rig();
        var system = r.Windows.Start(Game + "2", pid: 1234); // Windows can give this one a program's process number
        system.IsSystemSounds = true;
        var sonar = r.Windows.Start(@"C:\GG\SteelSeriesSonar.exe");
        var own = r.Windows.Start(@"C:\Apps\Other.exe", pid: (uint)Environment.ProcessId);
        var muted = r.Windows.Start(Game);
        muted.IsMuted = true;
        r.Watch(); r.Move(100); r.Core.Rescan(); r.Move(-100); r.Core.Close();
        Check.Equal(0, system.Written.Count + sonar.Written.Count + own.Written.Count, "writes");
        Check.True(muted.IsMuted && muted.Level == 1, "still muted, level back");
    }

    [Test] static void AProgramWindowsKeepsToItselfIsKnownByItsSession()
    {
        Check.Equal(@"\Device\HarddiskVolume3\Games\My Game.exe", MixPrograms.PathFromId(@"{0.0.0.00000000}.{ab}|\Device\HarddiskVolume3\Games\My Game.exe%b{00000000-0000-0000-0000-000000000000}"));
        Check.Equal(null, MixPrograms.PathFromId("{0.0.0.00000000}.{ab}|#%b{A9EF3FD9-4240-455E-A4D5-F2B3301887B2}"));
        Check.Equal(null, MixPrograms.PathFromId("nonsense"));
        var r = new Rig();
        r.Windows.Start(Game).Path = null;
        r.Watch(); r.Move(50);
        Check.Equal("Game", r.Core.Apps().Single().Name);
        Check.Near(Half, r.Windows.Discover().Single().Volume!.Value, 0.001);
        Check.Equal("ShooterGame", MixPrograms.NameFromFile(@"C:\x\ShooterGame-Win64-Shipping.exe"));
    }

    [Test] static void ASessionSharedByProcessesStillHasAProcessNumber()
    {
        Check.Equal(1234u, WindowsMixSystem.PidOf(0x0889000D, 1234)); // AUDCLNT_S_NO_SINGLE_PROCESS
        Check.Equal(1234u, WindowsMixSystem.PidOf(0, 1234));
        Check.Equal(0u, WindowsMixSystem.PidOf(unchecked((int)0x88890004), 1234)); // the device is gone
    }

    [Test] static void AWebPageInsideAProgramBelongsToThatProgram()
    {
        const string view = @"C:\Edge\msedgewebview2.exe";
        var all = new Dictionary<uint, (uint, long, string?)>
        {
            [10] = (1, 100, @"C:\Apps\WhatsApp.exe"), [20] = (10, 200, view), [30] = (20, 300, view),
            [40] = (50, 300, view), [50] = (1, 900, @"C:\Apps\Somebody.exe"), // number 50 was given to another program later
        };
        (uint, long, string?)? Look(uint pid) => all.TryGetValue(pid, out var p) ? p : null;
        Check.Equal(@"C:\Apps\WhatsApp.exe", MixPrograms.HostOf(30, Look));
        Check.Equal(null, MixPrograms.HostOf(40, Look));
        Check.Equal(null, MixPrograms.HostOf(99, Look));
        Check.Equal(MixSide.Chat, MixPrograms.Default(MixPrograms.KeyOf(@"C:\Apps\WhatsApp.exe")));
    }

    [Test] static void UnpluggingWhileMixedIsMadeUpForLater()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Move(50); r.Quiet();
        r.Windows.Gone = true;
        r.Core.Close();
        Check.True(!r.Core.Watch(SimulatedMix.Headset), "not there");
        Check.True(r.Core.IsOwed(SimulatedMix.Headset), "remembered");
        r.Windows.Gone = false;
        r.Move(0);
        r.Watch();
        Check.Equal(0.6f, game.Level, "back once the headset is");
        r.Move(50);
        r.Windows.Gone = true;
        r.Move(80); // a write that fails
        Check.True(r.Core.NeedsRescan, "noticed");
        r.Windows.Gone = false;
        r.Core.Rescan(); r.Move(0);
        Check.Equal(0.6f, game.Level, "and again");
    }

    [Test] static void ACallThatTurnsOtherSoundsDownDoesNotChangeLevels()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.9f);
        r.Watch(); r.Move(50); r.Quiet();
        r.Core.Fading();
        game.Change(0.06f); // if Windows shows its own lowering at all
        r.Core.Apply();
        game.Change(0.9f * Half);
        r.Core.Apply();
        r.Now += MixCore.FadeMs + 1;
        r.Core.Apply();
        Check.Equal(90, r.App("Game").Percent, "level not learned from the fade");
        r.Move(0);
        Check.Near(0.9, game.Level, 0.001);
    }

    [Test] static void AProgramsOwnVolumeAndPuttingEverythingBack()
    {
        var r = new Rig();
        var (game, chat) = (r.Windows.Start(Game, level: 0.6f), r.Windows.Start(Discord));
        r.Watch();
        r.Core.SetBase("game", 0.9f);
        Check.Equal(0.9f, game.Level, "set in the middle");
        r.Move(50);
        r.Core.SetBase("game", 0.3f); r.Core.SetBase("discord", 0.5f);
        Check.Near(0.3 * Half, game.Level, 0.001, "set while mixed");
        r.Quiet(); r.Core.Close();
        Check.True(game.Level == 0.3f && chat.Level == 0.5f, "closing keeps what the user chose here");
        Check.True(!r.Start().IsOwed(SimulatedMix.Headset), "nothing to wait for");
        r.Watch(); r.Move(-40);
        r.Core.PutAllBack(); r.Core.Apply();
        Check.True(r.Core.Position == 0 && game.Level == 0.6f && chat.Level == 1f, "as before BaseDeck changed anything");
        Check.True(!r.Core.HasChanged, "nothing left to put back");

        r.Core.SetBase("game", 0.9f);
        game.Change(0.5f); // the user, in Windows
        r.Core.PutAllBack();
        Check.Equal(0.5f, game.Level, "a later choice made elsewhere stays");
    }

    [Test] static void PuttingBackReachesProgramsThatAreClosed()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Core.SetBase("game", 0.9f); r.Move(50); r.Quiet();
        game.End(); r.Core.Rescan();
        r.Core.PutAllBack(); r.Core.Apply();
        game = r.Windows.Start(Game);
        r.Core.Rescan();
        Check.Near(0.6, game.Level, 0.001, "when it is started again");
    }

    [Test] static void SidesCanBeChosen()
    {
        var r = new Rig();
        var (game, player, chat) = (r.Windows.Start(Game), r.Windows.Start(Player), r.Windows.Start(@"C:\Apps\ms-teams.exe"));
        r.Core.Chosen["player"] = MixSide.Off;
        r.Watch(); r.Move(50);
        Check.True(game.Level < 0.4 && player.Written.Count == 0 && chat.Written.Count == 0, "game down, others alone");
        r.Core.SetSide("game", MixSide.Chat); r.Core.SetSide("player", MixSide.Game); r.Core.Apply();
        Check.True(game.Level == 1 && player.Level < 0.4, "changed over");
        r.Core.SetSide("player", MixSide.Off); r.Core.Apply();
        Check.Equal(1f, player.Level, "left alone means put back first");
    }

    [Test] static void NothingIsTurnedDownWhenItCannotBeWrittenDown()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game);
        r.Watch();
        Directory.CreateDirectory(r.File); // a folder in its place
        r.Move(50);
        Check.True(game.Written.Count == 0 && r.Core.Problem != null, "nothing done, and a reason");
        Directory.Delete(r.File);
        r.Core.Apply();
        Check.True(game.Level < 0.4 && r.Core.Problem == null, "works again");
        r.Core.Close();
        File.Delete(ErrorLog.FilePath);
    }

    [Test] static void ADamagedJournalIsPutAside()
    {
        var r = new Rig();
        foreach (var text in new[] { "{ nonsense", "null", """{"Entries":[null,{"Endpoint":"x","Session":"y","Base":7},{"Endpoint":"sim-out"}]}""" })
        {
            File.WriteAllText(r.File, text);
            Check.True(!r.Start().HasChanged, text);
        }
        Check.True(File.Exists(r.File + ".unreadable"), "kept");
        File.Delete(ErrorLog.FilePath);
    }

    [Test] static void UninstallingPutsBackWhatACrashLeft()
    {
        var r = new Rig();
        var (game, player) = (r.Windows.Start(Game, "My game", 0.6f), r.Windows.Start(Player, "My player", 0.8f));
        r.Watch(); r.Move(50); r.Quiet();
        player.End();
        var closed = MixCore.PutBackWhatIsLeft(r.Windows, r.File);
        Check.Equal(0.6f, game.Level, "running program");
        Check.Equal("My player", string.Join(",", closed), "the user is told about the other");
        Check.True(!r.Windows.IsOpen, "let go");
        r.Windows.Start(Player);
        Check.Equal(0, MixCore.PutBackWhatIsLeft(r.Windows, r.File).Count, "all done");
        Check.True(!File.Exists(r.File), "no journal left");
    }

    [Test] static void OnlySensibleReportsOfTheDialCount()
    {
        foreach (var (game, chat, position) in new (int, int, int?)[]
            { (100, 100, 0), (100, 60, -40), (0, 100, 100), (100, 0, -100), (75, 100, 25), (50, 50, null), (0, 0, null), (101, 100, null), (100, 255, null) })
            Check.Equal(position, MixCore.PositionOf(game, chat), $"{game}/{chat}");
        for (int p = -100; p <= 100; p++)
            Check.Equal(p, MixCore.PositionOf(MixCore.Level(p, MixSide.Game), MixCore.Level(p, MixSide.Chat)), "there and back");
        Check.True(MixCore.Snap(3) == 0 && MixCore.Snap(-3.4) == 0 && MixCore.Snap(5) == 5, "the middle is easy to hit");
        Check.True(MixCore.Share(100) == 1 && MixCore.Share(0) == 0, "ends");
    }

    // ---- The thread around it ----------------------------------------------------------------------

    [Test] static async Task TheMixerOnlyWatchesWhileThereIsAReason()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        using var m = new Mixer(() => r.Windows, r.File, new Dictionary<string, MixSide>());
        m.SetOutput(SimulatedMix.Headset);
        await Task.Delay(200);
        Check.True(r.Windows.Opened == 0, "in the middle: not even opened");
        m.Move(50);
        await Check.Eventually(() => game.Level < 0.21f, "turned down");
        var late = r.Windows.Start(Player);
        await Check.Eventually(() => late.Level < 0.4f, "a program that starts later too");
        int looked = r.Windows.Looked;
        await Task.Delay(500);
        Check.Equal(looked, r.Windows.Looked, "nothing is done while nothing happens");
        m.Move(0);
        await Check.Eventually(() => game.Level == 0.6f && late.Level == 1 && !r.Windows.IsOpen, "back, and let go");

        m.Move(50);
        await Check.Eventually(() => game.Level < 0.21f, "again");
        game.End();
        m.Move(0);
        await Check.Eventually(() => late.Level == 1, "the other is back");
        await Task.Delay(100);
        Check.True(r.Windows.IsOpen, "waits for the program that was closed");
        game = r.Windows.Start(Game);
        await Check.Eventually(() => Math.Abs(game.Level - 0.6f) < 0.001 && !r.Windows.IsOpen, "put back, then let go");
    }

    /// <summary>A virus scanner that has the file open for longer than BaseDeck waits at the start.</summary>
    [Test] static async Task AJournalInUseAtTheStartIsReadLater()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game, level: 0.6f);
        r.Watch(); r.Move(50); // and then it crashes
        Check.True(game.Level < 0.3f, "turned down");
        var scanner = File.Open(r.File, FileMode.Open, FileAccess.Read, FileShare.None);
        string? problem = null;
        using var m = new Mixer(() => r.Windows, r.File, new Dictionary<string, MixSide>());
        m.Changed += s => problem = s.Problem;
        m.SetOutput(SimulatedMix.Headset);
        await Check.Eventually(() => problem != null, "said");
        scanner.Dispose();
        await Check.Eventually(() => game.Level == 0.6f && problem == null, "put back, and the message is taken away", 15_000);
        File.Delete(ErrorLog.FilePath);
    }

    [Test] static async Task AFastSliderMakesFewWritesAndEndsRight()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game);
        using (var m = new Mixer(() => r.Windows, r.File, new Dictionary<string, MixSide>()))
        {
            m.SetOutput(SimulatedMix.Headset);
            for (int i = 1; i <= 300; i++) { m.Move(i % 90); if (i % 10 == 0) await Task.Delay(5); }
            m.Move(50);
            await Check.Eventually(() => Math.Abs(game.Level - Half) < 0.001, "the last position counts");
            Check.True(game.Written.Count < 60, $"{game.Written.Count} writes for 300 moves");
            await Check.Eventually(() => !File.ReadAllText(r.File).Contains("\"Moving\":true"), "exact levels written down once it is quiet");
        }
        Check.True(game.Level == 1 && !File.Exists(r.File), "ending puts everything back");
    }

    [Test] static async Task TheSoundServiceMayComeAndGo()
    {
        var r = new Rig();
        var game = r.Windows.Start(Game);
        using var m = new Mixer(() => r.Windows, r.File, new Dictionary<string, MixSide>());
        MixState? shown = null;
        m.Changed += s => shown = s;
        m.SetOutput(SimulatedMix.Headset); m.Show(true); m.Move(50);
        await Check.Eventually(() => game.Level < 0.4f && shown is { Reachable: true, Apps.Count: 1 }, "running");
        r.Windows.Gone = true;
        r.Windows.Raise(MixSignal.Lost);
        await Check.Eventually(() => shown is { Reachable: false }, "said so");
        r.Windows.Gone = false;
        r.Windows.Raise(MixSignal.Lost);
        await Check.Eventually(() => shown is { Reachable: true, Apps.Count: 1 }, "there again");
        m.SetOutput(null);
        await Check.Eventually(() => game.Level == 1 && !r.Windows.IsOpen, "another output: put back");
    }

    // ---- In the window -------------------------------------------------------------------------------

    private static Task InWindow(string settings, Action<WindowTests.Rig> setup, Func<WindowTests.Rig, SimulatedMix, Task> test)
    {
        var windows = new SimulatedMix();
        return WindowTests.Run(settings, r => { r.Mix = () => windows; setup(r); }, r => test(r, windows));
    }

    [Test] static Task OffMeansOff() => InWindow("{}", _ => { }, async (r, windows) =>
    {
        windows.Start(Game);
        await r.Connected();
        r.Window.MoveMix(0);
        foreach (var tab in AccessTests.Tabs(r.Window).Where(t => t != r.Window.TabMix)) { r.Window.ShowPage(tab); await Ui.Idle(20); }
        Check.True(!r.Window.MixRuns && windows.Opened == 0, "nothing is started");
        r.Window.ShowPage(r.Window.TabMix);
        await Check.Eventually(() => r.Window.PageMix.Row("game") != null, "the page shows what plays");
        r.Window.ShowPage(r.Window.TabHeadset);
        await Check.Eventually(() => !windows.IsOpen, "and stops looking when it is left");
        Check.True(!AppSettings.Load().MixUsed, "just looking isn't using");
    });

    [Test] static Task ThePageMixesAndRemembersSides() => InWindow("""{"MixSides":{"player":"chat","odd":"7","worse":null}}""", _ => { }, async (r, windows) =>
    {
        var (game, player) = (windows.Start(Game, "My game", 0.8f), windows.Start(Player, "My player"));
        game.Pause();
        var page = r.Window.PageMix;
        r.Window.ShowPage(r.Window.TabMix);
        await Check.Eventually(() => page.Row("game") != null && page.Row("player") != null, "listed");
        var row = page.Row("game")!;
        Check.True(page.Rows.Children[0] == page.Row("player"), "what plays comes first");
        Check.True(row.Title == "My game" && row.Level.Value == 80 && row.Game.IsChecked == true && page.Row("player")!.Chat.IsChecked == true, "name, level, sides");

        page.Mix.Value = 50;
        await Check.Eventually(() => Math.Abs(game.Level - 0.8f * Half) < 0.001, "slider");
        Check.True(page.GameValue.Text == "50%" && page.ChatValue.Text == "100%", "shares");
        Check.True(row.Level.Value == 80, "the program's own level stays");
        row.Level.Value = 60;
        await Check.Eventually(() => Math.Abs(game.Level - 0.6f * Half) < 0.001, "its own level");
        row.Off.IsChecked = true;
        await Check.Eventually(() => game.Level == 0.6f, "left alone");
        Check.Equal("off", AppSettings.Load().MixSides!["game"], "remembered");
        page.CentreBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check.True(r.Window.MixPosition == 0 && page.Mix.Value == 0, "centred");
        await Check.Eventually(() => page.PutBackBtn.IsEnabled, "can be put back");
        page.PutBackBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => game.Level == 0.8f && row.Level.Value == 80 && !page.PutBackBtn.IsEnabled, "as before BaseDeck");
        page.Mix.Value = -80;
        await Check.Eventually(() => player.Level < 0.2f, "towards the game");
        row.Game.IsChecked = true;
        page.Mix.Value = 80;
        await Check.Eventually(() => game.Level < 0.2f, "towards chat");
        game.End();
        await Check.Eventually(() => page.Row("game") == null, "gone from the page");
        await Check.Eventually(() => page.ClosedText.IsVisible && page.ClosedText.Text.Contains("My game"), "and the page says that it is still turned down");
        r.Window.ForceClose();
        Check.Equal(1f, player.Level, "closing puts it back");
    });

    [Test] static Task ThePageSaysWhyThereIsNothingToMix() => InWindow("{}", _ => { }, async (r, windows) =>
    {
        var page = r.Window.PageMix;
        r.Window.ShowPage(r.Window.TabMix);
        await Check.Eventually(() => page.OutputText.Text.StartsWith("Nothing is playing yet"), "nothing plays");
        windows.Start(Discord, "Discord", endpoint: "Speakers");
        r.Window.ShowPage(r.Window.TabHeadset); r.Window.ShowPage(r.Window.TabMix);
        await Check.Eventually(() => page.ElsewhereText.Text.StartsWith("Discord is outputting to Speakers"), "chat goes elsewhere");
        r.Audio.SetDefault("speakers");
        await Check.Eventually(() => page.OutputText.Text.Contains("another output") && page.SoundSettingsBtn.IsVisible && !page.ElsewhereText.IsVisible, "headset isn't the output: one advice, not two");
        var output = r.Audio.Output;
        r.Audio.Output = null;
        r.Audio.RaiseDevicesChanged();
        await Check.Eventually(() => page.OutputText.Text.Contains("doesn't list the headset") && !page.ElsewhereText.IsVisible, "headset isn't there");
        windows.Start(Game);
        r.Audio.Output = output;
        r.Audio.SetDefault("sim-out");
        await Check.Eventually(() => page.Row("game") != null && !page.OutputNote.IsVisible, "back");
    });

    [Test] static Task LevelsLeftByACrashAreBackWithoutOpeningThePage()
    {
        var windows = new SimulatedMix();
        var game = windows.Start(Game, level: 0.6f);
        // Start() of the window rig empties the data folder, so the crash is put in place by the simulated headset's first use.
        return WindowTests.Run("{}", r =>
        {
            r.Mix = () => windows;
            r.BeforeStart = () =>
            {
                var crashed = new MixCore(windows, new MixJournal(MixJournal.FileIn(AppEnv.DataDir)), () => 0);
                crashed.Watch(SimulatedMix.Headset); crashed.Position = 50; crashed.Apply(); crashed.Settle();
                Check.Near(0.2, game.Level, 0.001, "crashed while turned down");
            };
        }, async r =>
        {
            await Check.Eventually(() => game.Level == 0.6f && !windows.IsOpen, "back, and let go");
            Check.Equal(0, r.Window.MixPosition, "the mix starts in the middle");
        });
    }

    [Test] static Task CentringLetsGoOfTheKnob() => InWindow("{}", _ => { }, async (r, _) =>
    {
        var page = r.Window.PageMix;
        r.Window.ShowPage(r.Window.TabMix);
        await Ui.Idle(100);
        page.Mix.Value = 40;
        var thumb = ((System.Windows.Controls.Primitives.Track)page.Mix.Template.FindName("PART_Track", page.Mix)).Thumb;
        // The second press of a double-click takes hold of the knob before it counts as a double-click.
        thumb.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = System.Windows.UIElement.MouseLeftButtonDownEvent, Source = thumb });
        Check.True(thumb.IsDragging, "held");
        page.CentreAndLetGo();
        Check.True(!thumb.IsDragging && page.Mix.Value == 0 && r.Window.MixPosition == 0, "centred, and stays there");
    });

    [Test] static Task TheTrayPopUpMovesTheSameMix() => InWindow("{}", _ => { }, async (r, windows) =>
    {
        var f = new TrayFlyout();
        Ui.ShowOffScreen(f);
        int? asked = null;
        f.MixRequested += p => asked = p;
        f.Update(new FlyoutState { Station = true });
        Check.True(!f.MixRow.IsVisible, "not there before the mix was ever used");
        f.Update(new FlyoutState { Mix = 40 });
        await Ui.Idle(50);
        Check.True(f.MixRow.IsVisible && f.MixSlider.IsEnabled && f.MixSlider.Value == 40 && asked == null, "shown, also without the headset");
        Check.True(!f.MixSlider.IsMoveToPointEnabled, "a press beside the knob can be dragged on, as on the other sliders there");
        f.MixSlider.Value = 2;
        Check.True(asked == 0 && f.MixSlider.Value == 0, "the middle is easy to hit");
        f.ForceClose();
        r.Window.MoveMix(30);
        Check.True(AppSettings.Load().MixUsed, "used from now on");
    });

    // ---- The headset's dial -----------------------------------------------------------------------------

    [Test] static Task TheDialMovesTheMixOnlyWhenAskedTo() => InWindow("{}", r => r.Station!.MixGame = 80, async (r, windows) =>
    {
        var (w, s) = (r.Window, r.Station!);
        var game = windows.Start(Game);
        await r.Connected();
        Check.True(!s.Written.Any(x => x.Payload[0] is 0x49 or 0x8D), "the dial is left alone");
        w.PageMix.DialCheck.IsChecked = true;
        await Check.Eventually(() => s.ChatMix && s.SonarMode && w.MixPosition == 20, "on, from where the dial stands");
        Check.True(AppSettings.Load().MixDial && !w.Notices.IsShown("dial"), "remembered, and no question about GG");
        Check.True(w.DialMix.IsChecked == false && w.DialVolume.IsChecked == false, "neither GG's mix nor volume");
        s.TurnMix(50, 100);
        await Check.Eventually(() => w.MixPosition == 50 && Math.Abs(game.Level - Half) < 0.001, "turned");
        foreach (var (g, c) in new[] { (49, 100), (51, 100), (30, 30), (255, 100) }) s.TurnMix(g, c);
        await Ui.Idle(200);
        Check.Equal(50, w.MixPosition, "wavering and nonsense are ignored");
        s.TurnMix(100, 100);
        await Check.Eventually(() => w.MixPosition == 0 && game.Level == 1, "middle");
        w.PageMix.DialCheck.IsChecked = false;
        await Check.Eventually(() => !s.ChatMix && !s.SonarMode && w.DialVolume.IsChecked == true, "volume again");
        Check.Equal(0, s.Saves, "never saved to flash");
        Check.True(s.Written.All(x => StationProtocol.IsAllowed(StationProtocol.IsQuery(x.Payload[0]) ? x.Payload.AsSpan(0, 1) : x.Payload.AsSpan(0, 2))), "only known commands");
    });

    [Test] static Task ClosingGivesTheDialBack() => InWindow("""{"MixDial":true}""", _ => { }, async (r, _) =>
    {
        var s = r.Station!;
        await Check.Eventually(() => s.ChatMix, "taken when connecting", 8000);
        await Ui.Idle(900);
        s.Unplug();
        s.ChatMix = s.SonarMode = false; // it lost power
        await Check.Eventually(() => s.ChatMix, "taken again after replugging", 8000);
        await Ui.Idle(900);
        r.Window.ForceClose();
        Check.True(!s.ChatMix && !s.SonarMode && AppSettings.Load().MixDial, "given back, and remembered for the next time");
    });

    [Test] static Task GgGetsTheDialAndGivesItBack() => InWindow("""{"MixDial":true}""", _ => { }, async (r, _) =>
    {
        var (w, s) = (r.Window, r.Station!);
        await Check.Eventually(() => s.ChatMix && w.PageMix.DialStatus.Text.StartsWith("On."), "ours", 8000);
        r.Gg = true;
        await w.PollBatteryAsync();
        await Check.Eventually(() => !s.ChatMix && !s.SonarMode && w.PageMix.DialStatus.Text.Contains("GG is running"), "left to GG");
        s.ChatMix = s.SonarMode = true; // GG's own mix
        s.TurnMix(20, 100);
        await Ui.Idle(200);
        Check.Equal(0, w.MixPosition, "GG's dial doesn't move ours");
        r.Gg = false;
        await w.PollBatteryAsync();
        s.TurnMix(20, 100);
        await Check.Eventually(() => w.MixPosition == 80 && !w.Notices.IsShown("dial"), "ours again when GG has quit");
    });

    [Test] static Task ChoosingTheDialElsewhereEndsTheMixOnIt() => InWindow("""{"MixDial":true}""", _ => { }, async (r, _) =>
    {
        var (w, s) = (r.Window, r.Station!);
        await Check.Eventually(() => s.ChatMix && w.PageMix.DialStatus.Text.StartsWith("On."), "ours", 8000);
        w.DialVolume.IsChecked = true;
        await Check.Eventually(() => !s.ChatMix, "volume");
        Check.True(w.PageMix.DialCheck.IsChecked == false && !AppSettings.Load().MixDial, "unticked");
    });

    [Test] static async Task GamesAreNotLeftQuietWhenTheDialStopsMixing()
    {
        foreach (var how in new[] { "volume", "untick", "gg", "restore", "gg during sleep" })
            await InWindow("""{"MixDial":true}""", _ => { }, async (r, windows) =>
            {
                var (w, s, game) = (r.Window, r.Station!, windows.Start(Game));
                await DialOurs(r);
                s.TurnMix(20, 100);
                await Check.Eventually(() => game.Level < 0.3, "turned down with the dial");
                switch (how)
                {
                    case "volume": w.DialVolume.IsChecked = true; break;
                    case "untick": w.PageMix.DialCheck.IsChecked = false; break;
                    case "gg": r.Gg = true; await w.PollBatteryAsync(); break;
                    case "restore": await w.RestoreBackupAsync(); break;
                    default: w.Pause("sleep", MainWindow.PauseReason.Sleep); r.Gg = true; await w.ResumeAsync(10, MainWindow.PauseReason.Sleep); await r.Connected(); break;
                }
                await Check.Eventually(() => !s.ChatMix && game.Level == 1 && w.MixPosition == 0, how);
            });
        await InWindow("""{"MixDial":true}""", _ => { }, async (r, _) =>
        {
            await DialOurs(r);
            r.Station!.TurnMix(20, 100);
            await Check.Eventually(() => r.Window.MixPosition == 80, "dial");
            r.Window.MoveMix(30);
            r.Window.DialVolume.IsChecked = true;
            await Check.Eventually(() => !r.Station.ChatMix, "given up");
            await Ui.Idle(300);
            Check.Equal(30, r.Window.MixPosition, "what was set with the slider since then stays");
        });
    }

    internal static async Task DialOurs(WindowTests.Rig r)
    {
        await Check.Eventually(() => r.Station!.ChatMix && r.Window.PageMix.DialStatus.Text.StartsWith("On."), "the dial is ours", 8000);
        await Ui.Idle(300); // its position is read right after
    }

    [Test] static Task TheMixSetOnScreenSurvivesSleepUnlessTheDialWasTurned() => InWindow("""{"MixDial":true}""", _ => { }, async (r, _) =>
    {
        var (w, s) = (r.Window, r.Station!);
        async Task Sleep(Action during)
        {
            w.Pause("sleep", MainWindow.PauseReason.Sleep);
            during();
            await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
            await DialOurs(r);
        }
        await DialOurs(r);
        s.TurnMix(50, 100);
        await Check.Eventually(() => w.MixPosition == 50, "dial");
        await Sleep(() => { });
        Check.Equal(50, w.MixPosition, "goes on after sleep");
        w.MoveMix(0);
        await Sleep(() => { });
        Check.Equal(0, w.MixPosition, "centred on screen, and nobody touched the dial");
        await Sleep(() => s.MixGame = 30);
        Check.Equal(70, w.MixPosition, "turned while BaseDeck wasn't listening");
    });

    [Test] static Task AReadOnlyBaseStationKeepsItsDial() => InWindow("""{"MixDial":true}""", r => r.Station!.Corrupt = (op, x) => { if (op == 0xB0) x[6] = 0x77; return x; }, async (r, _) =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("model"), "read-only", 9000);
        await Ui.Idle(300);
        Check.True(!r.Station!.Written.Any(x => x.Payload[0] is 0x49 or 0x8D), "nothing sent");
        Check.True(r.Window.PageMix.DialStatus.Text.Contains("only reads"), r.Window.PageMix.DialStatus.Text);
        File.Delete(ErrorLog.FilePath);
    });

    [Test] static Task ADialThatCannotBeSetIsSaid() => InWindow("{}", _ => { }, async (r, _) =>
    {
        await r.Connected();
        r.Station!.FailWrites = true;
        await r.Window.ChooseMixDialAsync(true);
        Check.True(r.Window.PageMix.DialStatus.Text.Contains("didn't apply") && r.Window.PageMix.DialRetryBtn.Visibility == System.Windows.Visibility.Visible, r.Window.PageMix.DialStatus.Text);
        r.Station.FailWrites = false;
        r.Window.PageMix.DialRetryBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => r.Station.ChatMix && r.Window.PageMix.DialRetryBtn.Visibility == System.Windows.Visibility.Collapsed, "Retry button recovers dial setup");
    });

    [Test] static Task ADialThatWasOnlyHalfSetIsGivenBackToo() => InWindow("{}", _ => { }, async (r, _) =>
    {
        await r.Connected();
        var s = r.Station!;
        s.FailCommand = 0x49; // the first of the two commands arrives, the second doesn't
        await r.Window.ChooseMixDialAsync(true);
        Check.True(s.SonarMode && !s.ChatMix, "half done");
        s.FailCommand = null;
        await r.Window.ChooseMixDialAsync(false);
        Check.True(!s.SonarMode && !s.ChatMix, "undone when unticked");
        s.FailCommand = 0x49;
        await r.Window.ChooseMixDialAsync(true);
        s.FailCommand = null;
        r.Window.ForceClose();
        Check.True(!s.SonarMode, "or on exit");
    });

    [Test] static Task ADialThatCouldNotBeGivenBackIsTriedAgain() => InWindow("""{"MixDial":true}""", _ => { }, async (r, _) =>
    {
        var (w, s) = (r.Window, r.Station!);
        await Check.Eventually(() => s.ChatMix && w.PageMix.DialStatus.Text.StartsWith("On."), "ours", 8000);
        s.FailCommand = 0x49;
        await w.ChooseMixDialAsync(false);
        await Check.Eventually(() => s.ChatMix && w.Notices.IsShown("write"), "failed, and said so");
        s.FailCommand = null;
        await Check.Eventually(() => !s.ChatMix && !s.SonarMode, "without the user doing anything", 9000);
    });

    [Test] static Task ChoosingGgsMixWhileTheDialIsBeingSetWins() => InWindow("{}", _ => { }, async (r, _) =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        var taking = w.ChooseMixDialAsync(true);
        await Ui.Idle(50);
        w.DialMix.IsChecked = true;
        await taking;
        await Ui.Idle(1500);
        Check.True(s.ChatMix && s.SonarMode && w.DialMix.IsChecked == true, "GG's mix, as chosen last");
        w.ForceClose();
        Check.True(s.ChatMix, "and not taken away on exit");
    });
}

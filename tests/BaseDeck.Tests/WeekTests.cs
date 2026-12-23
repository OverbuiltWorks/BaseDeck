using System.Diagnostics;
using System.IO;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Games;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Several features at once, as in a week of ordinary use: none may disturb or outlast another, and leaving stays quick.</summary>
internal static class WeekTests
{
    private const string Everything = """
        {"TrayHintShown":true,"WelcomeSeen":true,"LastPreset":"Warm","LastPresetKey":"BaseDeck|Warm","MixDial":true,"ScreenOffMinutes":5,"Voice":{"On":true,"Used":true},"Games":[
          {"Name":"Alpha","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Footsteps","Noise":0,"Sidetone":0},
          {"Name":"Beta","Path":"D:\\B\\b.exe","Preset":"BaseDeck|Deep bass"}]}
        """;
    private static readonly RunningProgram ProgA = new(10, "a.exe", @"D:\A\a.exe"), ProgB = new(20, "b.exe", @"D:\B\b.exe"), Browser = new(90, "browser.exe", @"C:\Programs\Browser\browser.exe");
    /// <summary>A game in the background goes on for as long as the test.</summary>
    private static readonly GameTimes Quick = GameTests.Quick with { Away = TimeSpan.FromMinutes(1) };
    private const string GameExe = @"D:\A\a.exe", Discord = @"C:\Apps\Discord.exe";
    private static bool Plays(SimulatedStation s, string preset) => GameTests.Plays(s, preset);

    private static Task Run(Func<WindowTests.Rig, SimulatedPrograms, SimulatedMix, Task> test, Action<WindowTests.Rig>? setup = null)
    {
        var (programs, mix) = (new SimulatedPrograms(), new SimulatedMix());
        return WindowTests.Run(Everything, r => { r.Programs = programs; r.Mix = () => mix; r.GameTimes = Quick; setup?.Invoke(r); }, async r =>
        {
            await r.Connected();
            await test(r, programs, mix);
        });
    }

    private static string Notes(MainWindow w) => string.Join(" | ", new[] { "connection", "gg", "dial", "game", "made", "voice", "mix", "write", "model", "others", "screen", "games", "presets", "blind" }
        .Where(w.Notices.IsShown).Select(k => $"{k}: {w.Notices.TextOf(k)}"));

    [Test] static Task SleepAndExitWithEverythingOnAreQuickAndComplete() => Run(async (r, p, mix) =>
    {
        var (w, s, game) = (r.Window, r.Station!, mix.Start(GameExe));
        await MixTests.DialOurs(r);
        w.LedSlider.Value = 3;
        w.SetBand(0, 7);
        await Check.Eventually(() => s.Eq[0] == 34 && s.MicLed == 3, "own");
        var own = s.Eq;
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.Sidetone == 0, "profile");
        s.TurnMix(100, 40);
        await Check.Eventually(() => w.MixPosition == -60, "mix");
        await Ui.Idle(500);
        var clock = Stopwatch.StartNew();
        w.Pause("The PC is going to sleep", MainWindow.PauseReason.Sleep);
        long sleep = clock.ElapsedMilliseconds;
        Check.True(s.Eq.SequenceEqual(own) && s is { Noise: 2, Sidetone: 1, Saves: 1, ChatMix: false, SonarMode: false, Dark: true }, "all given back, saved and dark");
        await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0 && s.ChatMix && s.Picture == null, "goes on", 9000);
        await MixTests.DialOurs(r);
        await Ui.Idle(500);
        Check.Equal(-60, w.MixPosition, "the mix too");
        w.LedSlider.Value = 4;
        await Ui.Idle(200);
        clock.Restart();
        w.ForceClose();
        long exit = clock.ElapsedMilliseconds;
        Check.True(s.Eq.SequenceEqual(own) && s is { Noise: 2, Sidetone: 1, Saves: 2, ChatMix: false, Picture: null } && game.Level == 1, "all given back at exit");
        Check.True(sleep < 1900 && exit < 1900, $"in time: sleep {sleep} ms, exit {exit} ms; Windows waits two seconds");
    });

    [Test] static Task SleepWithABaseStationThatStoppedAnsweringIsQuickAndComplete() => Run(async (r, p, _) =>
    {
        var (w, s) = (r.Window, r.Station!);
        await MixTests.DialOurs(r);
        p.Show(ProgA);
        await Check.Eventually(() => Plays(s, "Footsteps") && s.Sidetone == 0, "profile");
        s.ReplyDelayMs = _ => -1;
        await Task.Delay(300);
        var clock = Stopwatch.StartNew();
        w.Pause("sleep", MainWindow.PauseReason.Sleep);
        Check.True(clock.ElapsedMilliseconds < 1900 && !Plays(s, "Footsteps") && !s.ChatMix && s.Dark, $"in time ({clock.ElapsedMilliseconds} ms) and complete");
    });

    [Test] static async Task AStuckUsbPortDelaysSleepAndExitByAFewSecondsAtMost()
    {
        foreach (bool dark in new[] { false, true })
            foreach (bool exit in new[] { false, true })
                await Run(async (r, p, _) =>
                {
                    var (w, s) = (r.Window, r.Station!);
                    await MixTests.DialOurs(r);
                    p.Show(ProgA);
                    await Check.Eventually(() => Plays(s, "Footsteps") && s.Sidetone == 0, "profile");
                    if (dark)
                    {
                        r.PcIdle = TimeSpan.FromMinutes(6);
                        w.SetLocked(true);
                        await Check.Eventually(() => s.Dark, "dark");
                    }
                    (s.HangWrites, s.WriteMs) = (true, 60_000);
                    var clock = Stopwatch.StartNew();
                    if (exit) w.EndSession(pcGoesOff: true); else w.Pause("sleep", MainWindow.PauseReason.Sleep);
                    Check.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
                    File.Delete(ErrorLog.FilePath);
                });
    }

    [Test] static Task ASoundServiceThatHangsDoesNotDelayTheHeadsetAtShutdown() => Ui.Run(async () =>
    {
        var (programs, answers) = (new SimulatedPrograms(), new ManualResetEventSlim(true));
        var r = new WindowTests.Rig { Programs = programs, GameTimes = Quick, Mix = () => { answers.Wait(); return new SimulatedMix(); } };
        r.Voice.Refuse = _ => { answers.Wait(); return Sound.SoundProblem.Gone; }; // tried again and again, so sooner or later it is inside a call
        await r.Start(Everything);
        var s = r.Station!;
        try
        {
            await r.Connected();
            programs.Show(ProgA);
            await Check.Eventually(() => s.Sidetone == 0 && s.ChatMix, "game");
            await Ui.Idle(500);
            answers.Reset();
            r.Window.MoveMix(50);
            await Task.Delay(1000);
            s.Written.Clear();
            long start = Environment.TickCount64;
            r.Window.EndSession(pcGoesOff: true);
            var sent = s.Written.Where(x => !StationProtocol.IsQuery(x.Payload[0])).Select(x => x.Tick - start).ToList();
            Check.True(sent.Count > 0 && sent[^1] < 1900, $"commands after {string.Join(", ", sent)} ms");
            Check.True(!Plays(s, "Footsteps") && s is { Sidetone: 1, ChatMix: false }, "everything back");
        }
        finally { answers.Set(); r.Window.ForceClose(); await Task.Delay(300); File.Delete(ErrorLog.FilePath); }
    });

    // ---- A week in random order --------------------------------------------------------------------

    private static async Task Week(int seed)
    {
        var random = new Random(seed);
        var steps = new List<string>();
        try
        {
            await Run(async (r, p, mix) =>
            {
                var (w, s) = (r.Window, r.Station!);
                var (game, chat) = (mix.Start(GameExe, level: 0.8f), mix.Start(Discord, level: 0.9f));
                var own = (s.Eq, s.EqSlot, s.Noise, s.Sidetone);
                int resets = 0;
                await MixTests.DialOurs(r);
                async Task Awake()
                {
                    await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
                    await w.ResumeAsync(10);
                }
                for (int i = 0; i < 45; i++)
                {
                    int what = random.Next(17);
                    steps.Add(what.ToString());
                    switch (what)
                    {
                        case 0: case 1: p.Show(ProgA); break;
                        case 2: p.Show(ProgB); break;
                        case 3: p.Close(ProgA, Browser); break;
                        case 4: p.Close(ProgB, Browser); break;
                        case 5: w.Pause("sleep", MainWindow.PauseReason.Sleep); await Task.Delay(random.Next(200)); await Awake(); break;
                        case 6: w.Pause("user"); await Task.Delay(random.Next(200)); await Awake(); break;
                        case 7: s.HeadsetOn = !s.HeadsetOn; s.Push(0xB7, 6, 8, (byte)(s.HeadsetOn ? 8 : 1)); break;
                        case 8:
                            s.Unplug();
                            if (random.Next(2) == 0) { (s.Eq, s.EqSlot, s.SonarMode, s.ChatMix, s.Picture) = (own.Eq, own.EqSlot, false, false, null); resets = s.Written.Count; steps[^1] += "p"; } // it lost power
                            break;
                        case 9: r.Gg = !r.Gg; await w.PollBatteryAsync(); break;
                        case 10: s.TurnMix(100, random.Next(100)); break;
                        case 11: s.TurnMix(random.Next(100), 100); break;
                        case 12: w.MoveMix(random.Next(-100, 101)); break;
                        case 13: w.PauseGame(random.Next(2) == 0); break;
                        case 14: r.PcIdle = TimeSpan.FromMinutes(random.Next(2) * 6); w.SetLocked(random.Next(2) == 0); break;
                        case 15: r.Audio.SetDefault(random.Next(2) == 0 ? "speakers" : "sim-out"); break;
                        case 16: if (w.LedSlider.IsEnabled) w.LedSlider.Value = random.Next(1, 11); break;
                    }
                    await Task.Delay(random.Next(4) switch { 0 => 5, 1 => 80, 2 => 300, _ => 700 });
                }
                // The evening: everything calm again.
                r.Gg = false; r.PcIdle = TimeSpan.Zero; w.SetLocked(false); r.Audio.SetDefault("sim-out");
                if (!s.HeadsetOn) { s.HeadsetOn = true; s.Push(0xB7, 6, 8, 8); }
                p.Close(ProgA, Browser); p.Close(ProgB, Browser);
                for (int i = 0; i < 90 && w.ConnText.Text != "Connected"; i++) { await w.PollBatteryAsync(); await Task.Delay(100); } // the real one asks every 20 s
                Check.Equal("Connected", w.ConnText.Text);
                await w.PollBatteryAsync();
                string State() => $"eq {string.Join(' ', s.Eq)} slot {s.EqSlot} noise {s.Noise} sidetone {s.Sidetone} dial {s.ChatMix}/{s.SonarMode} picture {s.Picture != null} mix {w.MixPosition} game {game.Level:0.00} chat {chat.Level:0.00} notes {Notes(w)}";
                await Task.Delay(3000);
                bool Good() => s.Eq.SequenceEqual(own.Eq) && (s.EqSlot, s.Noise, s.Sidetone) == (own.EqSlot, own.Noise, own.Sidetone) && s is { ChatMix: true, SonarMode: true, Picture: null };
                for (int i = 0; i < 400 && !Good(); i++) await Task.Delay(10);
                Check.True(Good(), "own settings, our dial, own screen: " + State());
                Check.True(!new[] { "game", "write", "connection", "dial", "gg", "screen" }.Any(w.Notices.IsShown), "nothing left to say: " + Notes(w));
                Check.True(!w.TrayText().Contains("Profile"), "tray " + w.TrayText());
                w.MoveMix(0);
                await Check.Eventually(() => Math.Abs(game.Level - 0.8) < 0.001 && Math.Abs(chat.Level - 0.9) < 0.001, "levels back: " + State());
                await Task.Delay(3000);
                w.ForceClose();
                Check.True(s is { ChatMix: false, SonarMode: false, Picture: null } && s.Eq.SequenceEqual(own.Eq), "closed: " + State());
                Check.True(!File.Exists(Path.Combine(AppEnv.DataDir, "before-game.json")), "no session left");
                // What was written to flash, whenever: only the user's own.
                var (eq, slot) = (own.Eq, own.EqSlot);
                foreach (var (x, n) in s.Written.Select((x, n) => (x.Payload, n)))
                {
                    if (n == resets && resets > 0) (eq, slot) = (own.Eq, own.EqSlot);
                    if (x[0] == 0x2E) slot = x[1];
                    else if (x[0] == 0x33) (eq, slot) = (x[1..11], 4);
                    else if (x[0] == 0x09) Check.True(eq.SequenceEqual(own.Eq) && slot == own.EqSlot, $"flash holds the own EQ (write {n})");
                }
            });
        }
        catch (Exception e) { throw new Exception($"{e.Message} (seed {seed}, steps {string.Join(' ', steps)})"); }
    }
    [Test] static Task ARandomWeek() => Week(1);
    [Test] static Task AnotherRandomWeek() => Week(3);
}

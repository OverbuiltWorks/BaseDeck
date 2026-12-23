using System.Windows;
using System.Windows.Controls;
using BaseDeck.Device;
using BaseDeck.Presets;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>What the last review before 1.1.0 found in the newest changes.</summary>
internal static class LastReviewTests
{
    /// <summary>What a controller does at a moment of somebody's play: what is held, and a packet number that counts every change.</summary>
    private delegate (uint Held, uint Packet) Play(double seconds);

    private static Play Pad(int seed, Func<Random, (uint Held, double Seconds)> next)
    {
        var rnd = new Random(seed);
        var parts = new List<(double Until, uint Held)>();
        double end = 0;
        return s =>
        {
            while (end <= s) { var (held, seconds) = next(rnd); parts.Add((end += seconds, held)); }
            int lo = 0, hi = parts.Count - 1;
            while (lo < hi) { int mid = (lo + hi) / 2; if (parts[mid].Until > s) hi = mid; else lo = mid + 1; }
            return (parts[lo].Held, (uint)lo);
        };
    }

    // Walks forward most of the time, looks around, presses something now and then.
    private static Play Walking(int seed) => Pad(seed, r => r.NextDouble() switch
    {
        < 0.45 => (XInput.Held(0, 0, 0, 0, short.MaxValue, 0, 0), 0.5 + r.NextDouble() * 4),
        < 0.75 => (XInput.Held((ushort)(r.Next(4) == 0 ? 0x1000 : 0), 0, 0, (short)r.Next(-32000, 32000), (short)r.Next(-32000, 32000), (short)r.Next(-32000, 32000), 0), 0.2 + r.NextDouble()),
        _ => (0, 0.3 + r.NextDouble() * 2),
    });

    // A turn-based or card game: a short press every few seconds.
    private static Play Taps(int seed) => Pad(seed, Alternating());
    private static Func<Random, (uint, double)> Alternating()
    {
        bool down = false;
        return r => (down = !down) ? (0u, 1 + r.NextDouble() * 4) : (XInput.Held(0x1000, 0, 0, 0, 0, 0, 0), 0.08 + r.NextDouble() * 0.1);
    }

    /// <summary>Hours of play without touching the keyboard, with the window's own way of looking (LookAtScreenAsync and PlanLook).</summary>
    private static (int Dark, double SecondsDark) Hours(Play play, bool packets, double hours, int minutes)
    {
        var start = new DateTime(2026, 1, 1);
        var care = new ScreenCare();
        care.SetMinutes(minutes);
        double t = 0, darkSince = 0, dark = 0;
        int times = 0;
        var pad = new GameControllers(i => i != 0 ? null : packets ? play(t).Packet : play(t).Held);
        TimeSpan Idle() { var idle = TimeSpan.FromSeconds(t); var played = start.AddSeconds(t) - pad.Used(start.AddSeconds(t)); return played < idle ? played.Value : idle; }
        while (t < hours * 3600)
        {
            var step = care.Look(start.AddSeconds(t), Idle(), false);
            if (step == ScreenCare.Step.GoDark) { t += 0.05; if (care.Look(start.AddSeconds(t), Idle(), false) != step) step = ScreenCare.Step.None; }
            if (step != ScreenCare.Step.None)
            {
                t += 0.1;
                care.Done(step);
                if (step == ScreenCare.Step.GoDark) { times++; darkSince = t; } else dark += t - darkSince;
                continue;
            }
            t += care.Soon(care.NextLook(start.AddSeconds(t), Idle(), false)!.Value, pad.Any).TotalSeconds;
        }
        return (times, dark);
    }

    [Test] static void WhoeverPlaysWithAControllerKeepsTheScreen()
    {
        var bad = new List<string>();
        foreach (var (name, make) in new (string, Func<int, Play>)[] { ("walking", Walking), ("taps", Taps) })
            foreach (int minutes in new[] { 5, 10 })
                foreach (bool packets in new[] { true, false })
                {
                    int times = 0; double dark = 0;
                    for (int seed = 0; seed < 10; seed++) { var (n, d) = Hours(make(seed), packets, 2, minutes); times += n; dark += d; }
                    if (!packets && times > 0) bad.Add($"{name} {minutes} min: {times}");
                }
        Check.Equal("", string.Join("; ", bad), "dark while somebody plays");
    }

    [Test] static Task AShortPressOnAControllerWakesTheScreen() => WindowTests.Run("""{"ScreenOffMinutes":5}""", r => { r.Controllers[0] = 0; r.PcIdle = TimeSpan.FromMinutes(6); }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "dark");
        await Task.Delay(1200);
        int woke = 0;
        for (int i = 0; i < 10; i++)
        {
            r.Controllers[0] = XInput.Held(0x1000, 0, 0, 0, 0, 0, 0);
            await Task.Delay(100);
            r.Controllers[0] = 0;
            await Task.Delay(1137);
            if (!r.Station!.Dark) { woke = i + 1; break; }
        }
        Check.Equal(1, woke, "which press on A woke it");
    });

    /// <summary>Windows keeps its own messages back while a game fills the screen.</summary>
    [Test] static Task ALowBatteryIsSaidDuringAFullScreenGame() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var said = new List<string>();
        r.Window.PopUp = (title, text) => said.Add($"{title}: {text}");
        r.Station!.Battery = 2;
        await r.Window.PollBatteryAsync();
        Check.Equal(0, said.Count, "on the desktop Windows' message is enough");
        r.FullScreen = true;
        r.Station.Battery = 1;
        await r.Window.PollBatteryAsync();
        Check.True(said.Count == 1 && said[0].StartsWith("Headset battery is low: 12% left."), string.Join("|", said));
    });

    private sealed class OffInTaskManager : Install.IStartAtSignIn
    {
        public Task<(bool On, string? Note)> ReadAsync() => Task.FromResult<(bool, string?)>((true, "Turned off in Task Manager under Startup apps. Turn it on there."));
        public Task SetAsync(bool on) => Task.CompletedTask;
    }

    [Test] static Task AStartTurnedOffInTaskManagerIsNoStart() => Ui.Run(async () =>
    {
        foreach (var f in System.IO.Directory.GetFiles(AppEnv.DataDir)) System.IO.File.Delete(f);
        System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.DataDir, "settings.json"), """{"Voice":{"On":true,"Used":true}}""");
        var w = new MainWindow(new AppServices { OpenStation = () => null, Audio = new Audio.SimulatedAudio(), ShowTray = false, StartAtSignIn = new OffInTaskManager(), Voice = new Sound.SimulatedVoice() });
        Ui.ShowOffScreen(w);
        w.ShowPage(w.TabMic);
        await Ui.Idle(600);
        bool said = w.PageMic.StartPanel.IsVisible;
        string text = w.PageMic.StartText.Text;
        w.ForceClose();
        Check.True(said, "the Microphone page says that it won't start: '" + text + "'");
    });

    /// <summary>The headset was off when BaseDeck let go in a game, so it still has the game's noise control. It comes on while the sound is being changed.</summary>
    [Test] static Task TheOwnNoiseControlComesBackAlsoWhenTheSoundIsBeingChanged() => WindowTests.Run("""{"Games":[{"Name":"A","Path":"D:\\A\\a.exe","Noise":0}]}""",
        r => { r.Programs = new Games.SimulatedPrograms(); r.GameTimes = GameTests.Quick; }, async r =>
    {
        var (w, s, p) = (r.Window, r.Station!, (Games.SimulatedPrograms)r.Programs);
        var game = new Games.RunningProgram(10, "a.exe", @"D:\A\a.exe");
        await r.Connected();
        p.Show(game);
        await Check.Eventually(() => s.Noise == 0, "game");
        s.HeadsetOn = false;
        s.Push(0xB7, 6, 8, 1);
        await Check.Eventually(() => w.ConnText.Text == "Headset is off", "off");
        w.Pause("Another Windows user is using this PC");
        p.Close(game, null);
        await Task.Delay(600);
        await w.ResumeAsync(50);
        await Check.Eventually(() => w.ConnText.Text == "Headset is off", "connected, headset off");
        await Task.Delay(1500);
        s.HeadsetOn = true;
        s.Push(0xB7, 6, 8, 8);
        await w.PollBatteryAsync();
        for (int i = 0; i < 50; i++) { w.SetBand(4, i % 2 == 0 ? 3 : 4); await Task.Delay(80); }
        await Task.Delay(4000);
        Check.Equal(2, s.Noise, "noise control");
    });

    /// <summary>Failed in two of six runs before.</summary>
    [Test] static async Task ADialTurnedWhileItIsGivenAwayLeavesNothingQuiet()
    {
        for (int i = 0; i < 4; i++)
            await WindowTests.Run("""{"MixDial":true}""", r => r.Mix = Audio.SimulatedMix.WithPrograms, async r =>
            {
                await MixTests.DialOurs(r);
                r.Window.PageMix.DialCheck.IsChecked = false;
                r.Station!.TurnMix(20, 100);
                await Check.Eventually(() => !r.Station.ChatMix, "given up");
                await Ui.Idle(900);
                Check.Equal(0, r.Window.MixPosition, "mix");
            });
    }

    /// <summary>"Back to your EQ" clicked just as the connection drops for a moment.</summary>
    [Test] static Task BackToYourEqJustAsTheCableComesOut() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        w.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32, "sent");
        await w.CompareAsync(true);
        s.Unplug();
        await w.CompareAsync(false);
        await Check.Eventually(() => w.ConnText.Text != "Connected", "gone");
        await r.Connected();
        await Task.Delay(9000);
        Check.Equal(4, s.EqSlot, "slot");
    });
}

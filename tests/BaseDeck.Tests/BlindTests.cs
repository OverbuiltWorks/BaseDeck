using System.IO;
using BaseDeck.Device;
using BaseDeck.Eq;
using BaseDeck.Sound;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The blind comparison: loudness, the hidden order, the music, and leaving the headset as it was.</summary>
internal static class BlindTests
{
    private static float[] Sine(double hz, double seconds, double amplitude = 1, int rate = Loudness.Rate, bool leftOnly = false)
    {
        var x = new float[(int)(seconds * rate) * 2];
        for (int i = 0; i < x.Length / 2; i++) { x[2 * i] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate)); x[2 * i + 1] = leftOnly ? 0 : x[2 * i]; }
        return x;
    }

    [Test] static void LoudnessFollowsTheStandard()
    {
        // The standard's own check: 997 Hz at full scale in one channel is -3.01.
        Check.Near(-3.01, Loudness.Of(Sine(997, 3, leftOnly: true)), 0.02);
        Check.Near(-0.0, Loudness.Of(Sine(997, 3)), 0.02);
        Check.True(double.IsNegativeInfinity(Loudness.Of(new float[Loudness.Rate * 4])), "silence");
        // A pause doesn't count.
        Check.Near(-0.0, Loudness.Of([.. Sine(997, 3), .. new float[Loudness.Rate * 6]]), 0.3);
        // An EQ band raises a tone at its centre by its gain.
        var g = new double[10]; g[5] = 6;
        Check.Near(6, Loudness.Of(Sine(1000, 3, 0.1), g) - Loudness.Of(Sine(1000, 3, 0.1)), 0.05);
    }

    [Test] static void BothSidesAreEquallyLoudAndCannotOverload()
    {
        var music = TestClip.Make();
        foreach (var p in Presets.BuiltInPresets.All)
        {
            var flat = new double[10];
            var t = Loudness.Match(music, p.Gains!, flat);
            Check.Near(Loudness.Of(music, p.Gains) + t[0], Loudness.Of(music, flat) + t[1], 0.01, p.Name);
            double boost = HardwareEq.AnalysisFrequencies().Max(f => HardwareEq.ResponseDb(p.Gains!, f)), peak = 20 * Math.Log10(music.Max(Math.Abs));
            Check.True(t.All(x => x <= 0) && peak + t[0] + boost <= 0.01, $"{p.Name}: only turned down, with room for the boost");
            Check.True(t.All(x => x > -14), $"{p.Name}: not needlessly quiet ({t[0]:0.0}, {t[1]:0.0})");
        }
    }

    [Test] static void TheOwnMusicLoopsAndHasEveryBand()
    {
        var m = TestClip.Make();
        Check.Equal(16 * Loudness.Rate * 2, m.Length, "sixteen seconds");
        Check.True(m.All(float.IsFinite) && Math.Abs(m.Max(Math.Abs) - 0.7) < 0.01, "level");
        double jump = Math.Abs(m[0] - m[^2]), usual = Enumerable.Range(1, 48000).Max(i => Math.Abs(m[2 * i] - m[2 * i - 2]));
        Check.True(jump <= usual, "no click where it starts again");
        // Every band of the EQ must be heard to change something.
        for (int b = 0; b < 10; b++)
        {
            var g = new double[10]; g[b] = -10;
            var cut = Loudness.Of(m) - Loudness.Of(m, g);
            Check.True(cut > 0.02, $"{HardwareEq.Labels[b]}: {cut:0.00} dB");
        }
    }

    [Test] static void TheOrderIsHiddenAndFair()
    {
        for (int seed = 0; seed < 50; seed++)
        {
            var t = new BlindTest(new Random(seed));
            int firstIsA = 0;
            while (!t.Done) { if (t.Behind(1) == 0) firstIsA++; Check.True(t.Behind(1) != t.Behind(2), "two different sounds"); t.Answer(1); }
            Check.Equal(BlindTest.Rounds / 2, firstIsA, "each side is first equally often");
            Check.True(t.Favourite == null && t.Result("X", "Y").Title == "No clear favorite", "always choosing sound 1 decides nothing");
        }
        BlindTest Vote(int a, int b) { var t = new BlindTest(new Random(3)); for (int i = 0; i < BlindTest.Rounds; i++) t.Answer(i < a ? (t.Behind(1) == 0 ? 1 : 2) : i < a + b ? (t.Behind(1) == 1 ? 1 : 2) : 0); return t; }
        Check.Near(2 / 256.0, Vote(8, 0).Luck, 1e-12);
        Check.Near(18 / 256.0, Vote(1, 7).Luck, 1e-12);
        Check.Equal("You prefer Balanced", Vote(8, 0).Result("Balanced", "No EQ").Title);
        Check.Equal("You prefer No EQ", Vote(1, 7).Result("Balanced", "No EQ").Title);
        Check.Equal("You lean toward Balanced", Vote(6, 2).Result("Balanced", "No EQ").Title);
        Check.Equal("No clear favorite", Vote(4, 4).Result("Balanced", "No EQ").Title);
        Check.Equal(2, Vote(3, 3).Undecided);
        Check.Equal("No clear favorite", Vote(0, 0).Result("Balanced", "No EQ").Title);
        Check.True(Vote(8, 0).Result("Balanced", "No EQ").Text.EndsWith("scores this high less than 1% of the time."), Vote(8, 0).Result("Balanced", "No EQ").Text);
        Check.True(Vote(7, 1).Result("Balanced", "No EQ").Text.EndsWith("only scores this high 7% of the time."), Vote(7, 1).Result("Balanced", "No EQ").Text);
        Check.True(!Vote(6, 2).Result("Balanced", "No EQ").Text.Contains("only"), "29% isn't little: " + Vote(6, 2).Result("Balanced", "No EQ").Text);
    }

    [Test] static void MusicFilesAreRead()
    {
        // 44.1 kHz, 16 bits: quiet for four seconds, then two loud ones.
        const int rate = 44100;
        var path = Path.Combine(AppEnv.DataDir, "song.wav");
        using (var w = new BinaryWriter(File.Create(path)))
        {
            int data = 6 * rate * 4;
            w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(data);
            foreach (var x in Sine(1000, 4, 0.01, rate).Concat(Sine(1000, 2, 0.5, rate))) w.Write((short)(x * 32767));
        }
        var m = AudioFile.ReadLoudestPart(path, 2);
        Check.Near(2 * 2 * Loudness.Rate, m.Length, 20);
        Check.Near(20 * Math.Log10(0.5), Loudness.Of(m), 0.2, "the loud part, at its own level");
        int crossings = 0;
        for (int i = Loudness.Rate; i < 2 * Loudness.Rate; i++) if (m[2 * i - 2 - Loudness.Rate] < 0 != m[2 * i - Loudness.Rate] < 0) crossings++;
        Check.Near(2000, crossings, 4, "still 1000 Hz");
        Check.True(m[0] == 0 && m[^1] == 0, "fades at both ends");
        File.WriteAllText(path, "This is not music.");
        Check.Throws<IOException>(() => AudioFile.ReadLoudestPart(path), "not music");
        Check.Throws<IOException>(() => AudioFile.ReadLoudestPart(path + "x"), "no such file");
        File.Delete(path);
    }

    [Test] static void ALongSongIsReadWithoutKeepingAllOfIt()
    {
        // Ten times the part that is kept, getting louder, with the loudest of it in the middle.
        const int rate = 48000, seconds = 3;
        var f = new AudioFile.Fullest(rate, seconds);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 30 * rate; i++)
        {
            float x = i / rate is >= 15 and < 18 ? 0.9f : i / (60f * rate);
            f.Add(x, i / (float)(1 << 24)); // exact, and too quiet to count
        }
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.True(used < 8L * rate * seconds * 3, $"{used / 1e6:0.0} MB for a part of {8.0 * rate * seconds / 1e6:0.0} MB");
        var part = f.Get();
        Check.Equal(2 * rate * seconds, part.Length);
        Check.True(part[0] == 0.9f && part[1] * (1 << 24) == 15 * rate && part[^1] * (1 << 24) == 18 * rate - 1, "the loudest part, in one piece");
        for (int i = 3; i < part.Length; i += 2) if ((part[i] - part[i - 2]) * (1 << 24) != 1) Check.True(false, "out of order");
        f = new(rate, seconds);
        for (int i = 0; i < 2 * rate + 100; i++) f.Add(i, i);
        Check.True(f.Get() is { Length: 2 * (2 * rate + 100) } all && all[^1] == 2 * rate + 99, "a short one is kept whole");
    }

    [Test] static void AFileThatNeverEndsIsGivenUp()
    {
        AudioFile.Watch? left = null;
        using var stopped = new ManualResetEventSlim();
        Check.Throws<IOException>(() => AudioFile.Watched<int>(w => { left = w; while (!w.GaveUp) Thread.Sleep(5); stopped.Set(); return 0; }, TimeSpan.FromMilliseconds(300)), "no sound ever comes");
        Check.True(left!.GaveUp && stopped.Wait(30000), "and its thread is told (it has the lowest priority)");
        Check.Equal(7, AudioFile.Watched(w => { for (int i = 0; i < 12; i++) { Thread.Sleep(50); w.Pieces++; } return 7; }, TimeSpan.FromMilliseconds(400)), "slow, but it comes");
        Check.Throws<IOException>(() => AudioFile.Watched<int>(_ => throw new IOException("x"), TimeSpan.FromSeconds(5)), "its errors arrive");
    }

    [Test] static Task TheComparisonKeepsTheKeyboardFocus() => Ui.Run(async () =>
    {
        BlindChoice[] c = [new("Warm", [0, 1, -2.5, -1.5, 0.5, 0, 0.5, 2, 0, 0], "a"), new("No EQ", new double[10], null)];
        var b = new BlindWindow(c, 0, 1, _ => Task.FromResult(true), () => new SilentPlayer(), TimeSpan.FromMilliseconds(5));
        var said = new List<string>();
        Speech.Said += said.Add;
        try
        {
            System.Windows.IInputElement? At() => System.Windows.Input.FocusManager.GetFocusedElement(b);
            Ui.ShowOffScreen(b);
            await Ui.Idle();
            b.StartBtn.Focus();
            await b.StartAsync();
            Check.True(At() == b.Hear1, "the first sound comes first, not " + At());
            Check.Equal("Warm,No EQ", string.Join(",", b.FirstBox.Items.Cast<object>()), "what a screen reader says for the entries of the list");
            while (b.Test is { Done: false } t)
            {
                Check.True(At() == b.Hear1, $"round {t.Round + 1}: {At()}");
                await b.HearAsync(1); await b.HearAsync(2);
                b.Better1.Focus();
                b.Answer(1);
            }
            Check.True(At() == b.UseBtn || At() == b.CloseBtn, "result: " + At());
            b.AgainBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check.True(At() == b.FirstBox, "again: " + At());
            Check.True(said.Contains("Round 1 of 8") && said.Contains("Round 8 of 8") && said.Contains(b.ResultTitle.Text), "said: " + string.Join(" / ", said));
        }
        finally { Speech.Said -= said.Add; b.Close(); }
    });

    [Test] static Task ComparingPlaysOnTheHeadsetAndLeavesNoTrace() => WindowTests.Run("{}", r => { r.Station!.EqSlot = 1; r.BlindFade = TimeSpan.FromMilliseconds(5); }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        var old = (byte[])s.Eq.Clone();
        var played = new HashSet<string>();
        BlindWindow? window = null;
        var closed = new TaskCompletionSource();
        await r.Window.BlindAsync(w =>
        {
            window = w;
            Ui.ShowOffScreen(w);
            // The real window is modal; here the message loop goes on until the comparison is over.
            var frame = new System.Windows.Threading.DispatcherFrame();
            w.Closed += (_, _) => frame.Continue = false;
            w.Dispatcher.InvokeAsync(async () =>
            {
                w.FirstBox.SelectedItem = w.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == "Balanced");
                await w.StartAsync();
                Check.True(!w.Better1.IsEnabled, "both have to be heard first");
                while (w.Test is { Done: false } t)
                {
                    await w.HearAsync(1); played.Add(Convert.ToHexString(s.Eq));
                    await w.HearAsync(2); played.Add(Convert.ToHexString(s.Eq));
                    w.Answer(t.Behind(1) == 0 ? 1 : 2);
                }
                Check.Equal("You prefer Balanced", w.ResultTitle.Text);
                w.Close();
            });
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        });
        Check.Equal(2, played.Count, "two EQs were played");
        Check.True(s.Eq.SequenceEqual(old) && s.EqSlot == 1, "the old curve and sound mode are back");
        await Task.Delay(300);
        Check.Equal(0, s.Saves, "nothing written to flash");
        Check.True(!File.ReadAllText(Path.Combine(AppEnv.DataDir, "settings.json")).Contains("\"Gains\""), "nothing left to put back");
        Check.True(r.Player!.Levels.Any(l => l == 0) && r.Player.Playing == null, "silent while switching, and stopped");
    });

    [Test] static Task AComparisonThatWasCutShortIsUndone() => WindowTests.Run("""{"EqBeforeBlindTest":{"Gains":[1,2,3,0,0,0,0,0,0,-4],"Slot":3}}""", _ => { }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.EqSlot == 3 && r.Station.Eq[0] == 22 && r.Station.Eq[9] == 12, "put back");
        await Check.Eventually(() => r.Window.EqValue(1) == 2 && r.Window.SmSmiley.IsChecked == true, "and shown");
    });

    // ---- When the headset doesn't take its own EQ back at once --------------------------------------

    private static Task InWindow(Func<WindowTests.Rig, Task> test, string settings = "{}", Action<WindowTests.Rig>? setup = null) => WindowTests.Run(settings, r =>
    {
        r.BlindFade = TimeSpan.FromMilliseconds(5);
        setup?.Invoke(r);
    }, async r => { await r.Connected(); await test(r); });

    private static async Task Hear(BlindWindow b, string preset)
    {
        b.FirstBox.SelectedItem = b.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == preset);
        await b.StartAsync();
        await b.HearAsync(1); await b.HearAsync(2);
    }

    /// <summary>A comparison that ends with "Deep bass" playing, which the headset doesn't let go of at the first try.</summary>
    private static async Task CompareAndFail(WindowTests.Rig r)
    {
        var s = r.Station!;
        await GameTests.Compare(r.Window, async b =>
        {
            await Hear(b, "Deep bass");
            if (!GameTests.Plays(s, "Deep bass")) await b.HearAsync(1);
            s.FailCommand = 0x33;
        });
        Check.True(GameTests.Plays(s, "Deep bass"), "still what was compared");
        s.FailCommand = null;
    }
    private static bool Pending => AppSettings.Load().EqBeforeBlindTest != null;

    [Test] static Task TheOwnEqIsPutBackAtTheNextTry() => InWindow(async r =>
    {
        var s = r.Station!;
        var own = (byte[])s.Eq.Clone();
        await CompareAndFail(r);
        r.Window.LedSlider.Value = 3; // any other change, which has the settings saved
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && !Pending, "back");
        Check.Equal(0, s.Saves, "saves before that");
        await Check.Eventually(() => s.Saves == 1, "then saved", 9000);
        Check.True(s.Eq.SequenceEqual(own) && r.Window.EqValue(0) == 2 && !r.Window.Notices.IsShown("write"), "with the own EQ");
    });

    [Test] static Task WhatWasComparedIsNeverSavedAndTriesDoNotGoOnForEver() => InWindow(async r =>
    {
        var s = r.Station!;
        var own = (byte[])s.Eq.Clone();
        await CompareAndFail(r);
        s.FailCommand = 0x33; // for longer
        r.Window.LedSlider.Value = 3;
        await Task.Delay(7000);
        Check.Equal(0, s.Saves, "saves");
        Check.True(Pending && r.Window.EqValue(0) == 2, "still to do, and the own EQ is what is shown");
        s.FailCommand = null;
        await r.Window.PollBatteryAsync();
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && !Pending, "back when the battery is asked the next time");
    });

    [Test] static Task AnEqMadeAfterAFailedPutBackStays() => InWindow(async r =>
    {
        var s = r.Station!;
        await CompareAndFail(r);
        r.Window.SetBand(0, 7); r.Window.SetBand(9, -3.5);
        await Check.Eventually(() => s.Eq[0] == 34 && s.Eq[9] == 13 && !Pending, "the new EQ");
        await Check.Eventually(() => s.Saves == 1, "saved", 9000);
        r.Station = null; s.Unplug();
        await Check.Eventually(() => r.Window.ConnText.Text != "Connected", "unplugged");
        r.Station = s;
        await r.Connected();
        await Task.Delay(800);
        Check.True(s.Eq[0] == 34 && s.Eq[9] == 13, $"after replugging too, not {string.Join(" ", s.Eq)}");
    });

    [Test] static Task ASoundModeChosenAfterAFailedPutBackStays() => InWindow(async r =>
    {
        var s = r.Station!;
        var own = (byte[])s.Eq.Clone();
        await CompareAndFail(r);
        r.Window.SmBass.IsChecked = true;
        await Check.Eventually(() => s.Eq.SequenceEqual(own) && !Pending, "the own curve is back behind it");
        await Task.Delay(500);
        Check.True(s.EqSlot == 1 && r.Window.SmBass.IsChecked == true, "and the choice plays");
    });

    [Test] static Task ClosingAfterAFailedPutBackPutsTheOwnEqBack() => InWindow(async r =>
    {
        var s = r.Station!;
        var own = (byte[])s.Eq.Clone();
        r.Window.LedSlider.Value = 3; // something to save
        await CompareAndFail(r);
        r.Window.ForceClose();
        Check.True(s.Eq.SequenceEqual(own) && s.MicLed == 3 && !Pending, "back, and nothing left for the next start to undo");
    });

    [Test] static Task GamesGoOnAfterAFailedPutBack()
    {
        var p = new Games.SimulatedPrograms();
        return InWindow(async r =>
        {
            await CompareAndFail(r);
            p.Show(new(10, "a.exe", @"D:\A\a.exe"));
            await Check.Eventually(() => GameTests.Plays(r.Station!, "Footsteps"), "the game gets its sound");
        }, GameTests.Settings, r => { r.Programs = p; r.GameTimes = GameTests.Quick; });
    }

    [Test] static Task AFavouriteCannotBeChosenInTheTrayDuringAComparison() => InWindow(async r =>
    {
        var (w, s) = (r.Window, r.Station!);
        w.PresetList.SelectedItem = w.PresetList.Items.OfType<Presets.EqPreset>().First(x => x.Name == "Warm");
        await Check.Eventually(() => GameTests.Plays(s, "Warm"), "Warm");
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        System.Windows.Forms.ToolStripMenuItem Film() { w.FillTrayMenu(menu.Items); return menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().First(i => i.Text == "Film"); }
        await GameTests.Compare(w, async b =>
        {
            await Hear(b, "Airy");
            Check.True(!Film().Enabled, "can't be clicked");
            w.PlayFavourite("BaseDeck|Film"); // from a pop-up that was open already
            await Task.Delay(300);
        });
        await Check.Eventually(() => GameTests.Plays(s, "Warm"), "as before");
        Check.True(w.PresetTitle.Text == "Warm" && AppSettings.Load().LastPresetKey == "BaseDeck|Warm" && Film().Enabled, "also by name: " + w.PresetTitle.Text);
    }, """{"Favorites":["BaseDeck|Film"]}""");

    [Test] static async Task GamesGoOnAfterRepluggingDuringAComparison()
    {
        foreach (bool echo in new[] { false, true })
        {
            var p = new Games.SimulatedPrograms();
            await InWindow(async r =>
            {
                var (w, s) = (r.Window, r.Station!);
                var own = s.Eq;
                await GameTests.Compare(w, async b =>
                {
                    await Hear(b, "Airy");
                    s.Unplug();
                    (s.Eq, s.EqSlot) = (own, 4); // it lost power
                    await Check.Eventually(() => w.ConnText.Text != "Connected", "gone");
                    await r.Connected();
                    await Task.Delay(300);
                });
                await Task.Delay(500);
                p.Show(new(10, "a.exe", @"D:\A\a.exe"));
                await Check.Eventually(() => GameTests.Plays(s, "Footsteps"), "the game gets its sound, notice: " + w.Notices.TextOf("game"));
            }, GameTests.Settings, r => { r.Programs = p; r.GameTimes = GameTests.Quick; r.Station!.Echo = echo; });
        }
    }

    [Test] static Task WithoutTheHeadsetItSaysWhatIsMissing() => WindowTests.Run("{}", r => r.Audio.SetDefault("speakers"), async r =>
    {
        await r.Connected();
        await r.Window.BlindAsync(_ => throw new InvalidOperationException("shown"));
        Check.True(r.Window.Notices.TextOf("blind")!.Contains("sound output"), "says so");
        r.Audio.SetDefault(r.Audio.Output!.Id);
        r.Station!.HeadsetOn = false;
        r.Station.Push(0xB7, 0, 8, 1);
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "off");
        await r.Window.BlindAsync(_ => throw new InvalidOperationException("shown"));
        Check.True(r.Window.Notices.TextOf("blind")!.Contains("Turn the headset on"), "says so");
    });
}

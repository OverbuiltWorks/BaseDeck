using System.IO;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The real main window against the simulated headset.</summary>
internal static class WindowTests
{
    internal sealed class Rig
    {
        public readonly SimulatedAudio Audio = new();
        public SimulatedStation? Station = new();
        public Device.Models.SimulatedBus? Bus;
        public bool Gg;
        public readonly VolumeTests.FakeInput Input = new();
        public MainWindow Window = null!;
        public string? Copied;
        public Sound.SilentPlayer? Player;
        public TimeSpan? BlindFade;
        public TimeSpan PcIdle;
        /// <summary>Four slots; null is empty, and the number changes with every movement.</summary>
        public readonly uint?[] Controllers = new uint?[4];
        public int ControllerLooks;
        public bool FullScreen;
        public bool StartsAtSignIn;
        public Sound.SimulatedVoice Voice = new();
        public readonly List<string> Opened = new();
        /// <summary>Answers instead of the internet.</summary>
        public Func<System.Net.Http.HttpMessageHandler>? Web;
        public Func<IMixSystem> Mix = () => new SimulatedMix();
        /// <summary>For files that must be there when the window starts.</summary>
        public Action? BeforeStart;
        public Games.IPrograms Programs = new Games.SimulatedPrograms();
        public Games.GameTimes GameTimes = Games.GameTimes.Default;
        public Input.IHotkeyHost? Hotkeys;

        public async Task Start(string? settings = "{}")
        {
            foreach (var f in Directory.GetFiles(AppEnv.DataDir)) File.Delete(f);
            if (settings != null) File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), settings);
            BeforeStart?.Invoke();
            Window = NewWindow();
            await Ui.Idle();
        }

        public MainWindow NewWindow()
        {
            var window = new MainWindow(new AppServices
            {
                OpenStation = () => Station?.Open(), Headsets = Bus, Audio = Audio, VolumeInput = () => Input, Mix = Mix, GgRunning = () => Gg, ShowTray = false, Copy = t => { Copied = t; return true; },
                LoopPlayer = () => Player = new Sound.SilentPlayer(), BlindFade = BlindFade,
                PcIdle = () => PcIdle, FullScreen = () => FullScreen, Controller = i => { ControllerLooks++; return Controllers[i]; }, StartAtSignIn = new FakeStart(StartsAtSignIn),
                Programs = () => Programs, GameTimes = GameTimes,
                StartTime = TimeSpan.FromMilliseconds(50), ReconnectEvery = TimeSpan.FromMilliseconds(300),
                Voice = Voice, VoiceHurry = 0.05, OpenLink = l => { Opened.Add(l); return true; }, Web = Web,
                Hotkeys = () => Hotkeys ?? new Input.SimulatedHotkeys(),
            });
            Ui.ShowOffScreen(window);
            return window;
        }
        public Task Connected() => Check.Eventually(() => Window.ConnText.Text == "Connected", $"connected (says '{Window.ConnText.Text}')", 8000);
    }

    /// <summary>Remembers the switch, as Windows would.</summary>
    internal sealed class FakeStart(bool on) : Install.IStartAtSignIn
    {
        public bool On = on;
        public Task<(bool On, string? Note)> ReadAsync() => Task.FromResult<(bool, string?)>((On, null));
        public Task SetAsync(bool to) { On = to; return Task.CompletedTask; }
    }

    internal static Task Run(string? settings, Action<Rig> setup, Func<Rig, Task> test) => Ui.Run(async () =>
    {
        var r = new Rig();
        setup(r);
        await r.Start(settings);
        try { await test(r); }
        finally { r.Window.ForceClose(); }
        string log = File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath) : "";
        Check.Equal("", log, "error.log");
    });

    private static int Commands(SimulatedStation s) => s.Written.Count(w => !StationProtocol.IsQuery(w.Payload[0]));

    [Test] static Task ConnectingChangesNothingOnTheHeadset() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        await Task.Delay(1500);
        Check.Equal(0, Commands(r.Station!), "commands sent");
        Check.True(r.Window.VolSlider.IsEnabled && r.Window.VolSlider.Value == 50, "volume shown");
    });

    [Test] static Task GgDialIsOnlyChangedWithConsentAndCanBeGivenBack() => Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = true; }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Notices.IsShown("dial"), "the user is asked");
        Check.Equal(0, Commands(r.Station!), "commands before consent");
        r.Window.DialVolume.IsChecked = true;
        await Check.Eventually(() => !r.Station!.SonarMode && !r.Station.ChatMix, "volume dial");
        Check.True(!r.Window.Notices.IsShown("dial"), "notice gone");
        r.Window.DialMix.IsChecked = true;
        await Check.Eventually(() => r.Station!.SonarMode && r.Station.ChatMix, "given back to GG");
    });

    [Test] static Task ConsentIsRememberedButNotUsedAgainstARunningGg() => Run("""{"Dial":"volume"}""", r => { r.Station!.SonarMode = r.Station.ChatMix = true; r.Gg = true; }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Notices.TextOf("gg")?.Contains("dial") == true, "told about GG");
        Check.True(r.Station!.SonarMode, "left alone while GG runs");
        r.Gg = false;
        r.Station.Unplug();
        await Check.Eventually(() => !r.Station.SonarMode, "changed at the next connection without GG", 9000);
    });

    [Test] static Task UnpluggingAndReplugging() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        r.Station = null;
        s.Unplug();
        await Check.Eventually(() => r.Window.ConnText.Text == "Base station not found", "noticed");
        Check.True(!r.Window.VolSlider.IsEnabled && !r.Window.NcAnc.IsEnabled, "controls off");
        r.Station = s;
        await r.Connected();
        Check.True(r.Window.VolSlider.IsEnabled && r.Window.NcAnc.IsEnabled, "controls on");
    });

    [Test] static Task HeadsetOffDisablesWhatLivesInTheHeadset() => Run("{}", r => r.Station!.HeadsetOn = false, async r =>
    {
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "said so");
        Check.True(r.Window.VolSlider.IsEnabled && r.Window.GainLow.IsEnabled && !r.Window.NcAnc.IsEnabled && !r.Window.MicSlider.IsEnabled, "right controls");
        r.Station!.HeadsetOn = true;
        r.Station.Push(0xB7, 6, 8, 8);
        await r.Connected();
        Check.True(r.Window.NcAnc.IsEnabled, "on again");
    });

    [Test] static Task AStationThatDoesNotAnswerIsExplained() => Run("{}", r => r.Station!.ReplyDelayMs = _ => -1, async r =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("connection"), "explained", 12000);
        Check.Equal(0, Commands(r.Station!), "commands");
        r.Station!.ReplyDelayMs = null;
        await r.Connected();
        Check.True(!r.Window.Notices.IsShown("connection"), "cleared");
    });

    [Test] static Task AFailedWriteIsShownAndTheControlGoesBack() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Station!.FailWrites = true;
        r.Window.GainLow.IsChecked = true;
        await Check.Eventually(() => r.Window.Notices.IsShown("write"), "shown");
        r.Station.FailWrites = false;
        r.Window.GainLow.IsChecked = false;
        r.Window.GainLow.IsChecked = true;
        await Check.Eventually(() => r.Station.Gain == 1 && !r.Window.Notices.IsShown("write"), "works again");
    });

    [Test] static Task SleepAndOtherUsersLetGoOfTheHeadset() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.Pause("Another Windows user is using this PC");
        int before = r.Station!.Written.Count;
        await Task.Delay(1000);
        Check.Equal(before, r.Station.Written.Count, "silent while paused");
        Check.Equal("Another Windows user is using this PC", r.Window.ConnText.Text);
        await r.Window.ResumeAsync(10);
        await r.Connected();
    });

    internal static void Press(MainWindow w, string text) => Descendants(w.Notices).OfType<System.Windows.Controls.Button>().Single(b => (string)b.Content == text)
        .RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static IEnumerable<System.Windows.DependencyObject> Descendants(System.Windows.DependencyObject o) =>
        Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(o)).Select(i => System.Windows.Media.VisualTreeHelper.GetChild(o, i)).SelectMany(c => Descendants(c).Prepend(c));

    [Test] static Task WakingUpWithAnotherUserAtThePcDoesNotTakeTheHeadset() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.Pause("other user");
        r.Window.Pause("sleep", MainWindow.PauseReason.Sleep);
        await r.Window.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await Task.Delay(500);
        Check.Equal("other user", r.Window.ConnText.Text, "still let go");
        await r.Window.ResumeAsync(10);
        await r.Connected();
    });

    [Test] static Task LeavingTheDialAloneSendsNothing() => Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = true; }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Notices.IsShown("dial"), "the user is asked");
        Press(r.Window, "Leave it");
        await Task.Delay(300);
        Check.Equal(0, Commands(r.Station!), "commands");
        Check.True(!r.Window.Notices.IsShown("dial") && AppSettings.Load().Dial == "chatmix", "remembered");
    });

    [Test] static Task TheDialQuestionGoesWhenGgGivesTheDialBack() => Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = r.Gg = true; }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Notices.TextOf("gg")?.Contains("dial") == true, "the user is asked");
        r.Gg = r.Station!.SonarMode = r.Station.ChatMix = false;
        await r.Window.PollBatteryAsync();
        Check.True(!r.Window.Notices.IsShown("dial") && !r.Window.Notices.IsShown("gg") && r.Window.DialVolume.IsChecked == true, "settled");
    });

    [Test] static Task RestoringCoversTheMicrophoneTheDialAndTheGain() => Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = true; }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        r.Audio.Input!.SetLevel(0.9f);
        w.MicSlider.Value = 1;
        w.DialVolume.IsChecked = true;
        w.GainLow.IsChecked = true;
        await Check.Eventually(() => s.MicVolume == 1 && s.Gain == 1 && !s.SonarMode, "changed");
        s.TurnKnob(5); // turned up to make up for the low gain
        // A reading that was on its way can still show the state from before: ask until it is gone.
        async Task Poll(bool on) { s.HeadsetOn = on; for (int i = 0; i < 25 && w.RestoreBtn.IsEnabled != on; i++) { await w.PollBatteryAsync(); await Task.Delay(200); } }
        await Poll(on: false);
        Check.True(!w.RestoreBtn.IsEnabled, "not while the headset is off");
        await Poll(on: true);
        await w.RestoreBackupAsync();
        Check.True(s.MicVolume == 7 && s.Gain == 2 && s.SonarMode, "restored");
        Check.Near(0.9, r.Audio.Input.Level!.Value, 0.001, "Windows' microphone level");
        Check.Equal(5, s.Volume, "the volume stays");
        Check.True(w.DialMix.IsChecked == true && w.DialVolume.IsChecked == false && AppSettings.Load().Dial == "chatmix", "dial shown as it is");
    });

    [Test] static Task RestoringWhileComparingStays() => Run("{}", r => r.Station!.EqSlot = 0, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        w.SetBand(0, 5);
        await Check.Eventually(() => s.EqSlot == 4 && w.CompareBtn.IsEnabled, "own EQ plays");
        await w.CompareAsync(true);
        await w.RestoreBackupAsync();
        w.ForceClose();
        await Task.Delay(200);
        Check.Equal(0, s.EqSlot, "the old sound mode, also after closing");
        Check.Equal(1, s.Saves, "saved");
    });

    [Test] static Task SharingAndImportingInTheWindow() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.SetBand(0, 5);
        w.ShareBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check.True(r.Copied!.StartsWith("BaseDeck EQ \"My EQ\": +5 "), r.Copied!);
        var dialog = new ImportDialog("something private");
        Check.True(dialog.Box.Text == "" && !dialog.Ok.IsEnabled, "other clipboard text isn't shown");
        dialog = new ImportDialog("hey " + r.Copied);
        Check.True(dialog.Ok.IsEnabled && dialog.NameBox.Text == "My EQ", "recognised");
        await w.ImportAsync(dialog.Result!, "Bass");
        await Check.Eventually(() => r.Station!.Eq[0] == 30 && w.PresetTitle.Text == "Bass", "imported, chosen and playing");
        File.Delete(Presets.PresetLibrary.MineDir + "\\Bass.json");
    });

    [Test] static Task AReadOnlyStationLeavesTheVolumeKeysToWindows() => Run("{}", r => r.Station!.Corrupt = (op, x) => { if (op == 0xB0) x[6] = 0x77; return x; }, async r =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("model"), "read-only", 9000);
        await Task.Delay(800);
        Check.True(File.ReadAllText(ErrorLog.FilePath).Contains("unexpected layout"), "logged for a bug report");
        File.Delete(ErrorLog.FilePath);
        Check.True(!r.Input.Active(), "keys not taken");
        Check.Equal(0, Commands(r.Station!), "commands");
    });

    [Test] static Task DeletingAPresetDeletesTheOneThatWasAskedAbout() => Run("{}", _ => { WritePreset("Delete A", 1); WritePreset("Delete B", 2); }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        Presets.EqPreset P(string n) => w.PresetList.Items.OfType<Presets.EqPreset>().First(p => p.Name == n);
        var a = P("Delete A");
        w.PresetList.SelectedItem = a;
        await Check.Eventually(() => w.EqValue(0) == 1, "A plays");
        w.PresetList.SelectedItem = P("Delete B"); // chosen in the tray while the question about A was open
        await Check.Eventually(() => w.EqValue(0) == 2, "B plays");
        w.DeleteMine(a);
        Check.True(!File.Exists(a.FilePath) && File.Exists(P("Delete B").FilePath), "A is deleted, B isn't");
        Check.Equal("Delete B", w.PresetTitle.Text);
        w.SetBand(0, -8);
        w.UndoBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check.True(w.PresetList.SelectedItem == P("Delete B") && w.DeleteBtn.IsVisible, "undo still knows B after the list was read again");
        File.Delete(P("Delete B").FilePath!);
    });

    [Test] static void OldNamesWithSpacesStillMatch()
    {
        var file = Path.Combine(AppEnv.DataDir, "settings.json");
        File.WriteAllText(file, """{"Favorites":["My presets|Bass ","Game|X"],"LastPreset":" Bass "}""");
        var s = AppSettings.Load();
        Check.Equal("My presets|Bass,Game|X,Bass", string.Join(",", s.Favorites.Append(s.LastPreset)));
        File.Delete(file);
    }

    [Test] static Task FlashIsSavedOnceAfterManyChanges() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        for (int i = 0; i < 20; i++) { r.Window.LedSlider.Value = 1 + i % 10; await Task.Delay(30); }
        Check.Equal(0, r.Station!.Saves, "saves while changing");
        await Check.Eventually(() => r.Station.Saves == 1, "saved once", 5000);
        Check.Equal(10, r.Station.MicLed, "the last value arrived");
    });

    private static void WritePreset(string name, params double[] gains)
    {
        Directory.CreateDirectory(Presets.PresetLibrary.MineDir);
        Presets.PresetLibrary.SaveMine(name, gains.Concat(new double[10]).Take(10).ToArray());
    }

    [Test] static Task ItsOwnChangesComingBackAsEventsDoNotUndoAnything() => Run("{}", r => { r.Station!.Echo = true; WritePreset("Echo test", 3, 2, 1); }, async r =>
    {
        await r.Connected();
        var p = r.Window.PresetList.Items.OfType<Presets.EqPreset>().First(x => x.Name == "Echo test");
        r.Window.PresetList.SelectedItem = p;
        await Check.Eventually(() => r.Station!.Eq[0] == 26, "played");
        r.Window.TrSlider.Value = 9;
        r.Window.NcTr.IsChecked = true;
        await Task.Delay(2500);
        Check.Equal("Echo test", r.Window.PresetTitle.Text);
        Check.True(r.Window.PresetList.SelectedItem == p && r.Window.NcTr.IsChecked == true && r.Window.TrSlider.Value == 9, "still chosen");
        File.Delete(p.FilePath!);
    });

    [Test] static Task ChangesMadeOnTheBaseStationAreFollowed() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        s.Eq = [40, 20, 20, 20, 20, 20, 20, 20, 20, 20];
        int before = s.Written.Count;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 40; i++) { s.Push(0x31, 1, 40); await Task.Delay(10); }
        await Check.Eventually(() => r.Window.EqValue(0) == 10, "new curve shown");
        // At most one reading in a quarter of a second; on a busy PC this takes longer.
        int readings = s.Written.Skip(before).Count(w => w.Payload[0] == StationProtocol.SonarFlag), most = Math.Min(3 + (int)(clock.ElapsedMilliseconds / 250), 25);
        Check.True(readings <= most, $"40 events don't cause 40 readings, but {readings} (at most {most})");
        s.Gain = 1; s.EqSlot = 2; s.MicMuted = true;
        s.Push(0xBB, 1);
        await Check.Eventually(() => r.Window.GainLow.IsChecked == true && r.Window.SmFocus.IsChecked == true, "gain and sound mode followed");
        Check.Equal(0, Commands(s), "commands");
    });

    [Test] static Task ASoundModeChosenRightAfterAnEqChangeStays() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.SetBand(0, 5);
        r.Window.SmBass.IsChecked = true;
        await Task.Delay(700);
        Check.Equal(1, r.Station!.EqSlot, "slot");
        r.Window.SetBand(0, 6);
        await Task.Delay(140); // now the curve is on its way
        r.Window.SmSmiley.IsChecked = true;
        await Task.Delay(900);
        Check.Equal(3, r.Station.EqSlot, "slot");
        Check.True(r.Window.SmSmiley.IsChecked == true, "shown");
    });

    [Test] static Task MutedSoundAndMicrophoneAreShown() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.MuteBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => r.Window.VolValue.Text == "Muted" && r.Window.TrayText().Contains("Muted"), "sound muted");
        r.Window.MuteBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => r.Window.VolValue.Text == "50%", "unmuted");
        r.Station!.MicMuted = true;
        r.Station.Push(0xBB, 1);
        await Check.Eventually(() => r.Window.MicMutedText.Text.Contains("muted") && r.Window.TrayText().Contains("mic muted"), "microphone muted");
    });

    [Test] static Task TheMicrophoneCanBeMutedHere() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s, mic) = (r.Window, r.Station!, r.Audio.Input!);
        int sent = Commands(s);
        void Click() => w.MicMuteBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Click();
        Check.True(mic.Muted == true && w.MicValue.Text == "Muted" && w.TrayText().Contains("mic muted"), "muted: " + w.MicValue.Text);
        Click();
        Check.True(mic.Muted == false && w.MicValue.Text.EndsWith('%') && !w.TrayText().Contains("mic muted"), "and back");
        mic.Change(muted: true, mic.Level!.Value);
        await Check.Eventually(() => w.MicValue.Text == "Muted", "muted by another program");
        Click();
        s.MicMuted = true;
        s.Push(0xBB, 1);
        await Check.Eventually(() => !w.MicMuteBtn.IsEnabled && w.MicValue.Text == "Muted", "with the headset's button only that button helps");
        s.MicMuted = false;
        s.Push(0xBB, 0);
        await Check.Eventually(() => w.MicMuteBtn.IsEnabled && w.MicValue.Text != "Muted", "on again");
        Check.True(mic.Muted == false && Commands(s) == sent, "nothing is sent to the headset");
    });

    [Test] static Task TheFirstLaunchIsExplainedOnce() => Run(null, r => r.Station = null, async r =>
    {
        await Check.Eventually(() => r.Window.Welcome?.StateText.Text.Contains("USB cable") == true, "how to connect");
        Check.True(!r.Window.PageHeadset.IsVisible && !r.Window.Header.IsVisible && !r.Window.Welcome!.Sounds.IsEnabled, "only the welcome, and nothing to try yet");
        r.Station = new SimulatedStation();
        await r.Connected();
        await Check.Eventually(() => r.Window.Welcome!.Sounds.IsEnabled && r.Window.Welcome.StateTitle.Text.Contains("connected"), "ready");
        Check.Equal(0, Commands(r.Station!), "commands");
        r.Window.EndWelcome();
        Check.True(r.Window.PageHeadset.IsVisible && r.Window.Header.IsVisible && r.Window.Welcome == null, "the window itself");
        Check.True(File.ReadAllText(Path.Combine(AppEnv.DataDir, "settings.json")).Contains("\"WelcomeSeen\": true"), "remembered");
    });

    [Test] static Task TheFirstLaunchPlaysSoundsAndPutsTheOldOneBack() => Run(null, r => { r.Station!.EqSlot = 2; r.Station.Eq[0] = 24; }, async r =>
    {
        await r.Connected();
        var old = (byte[])r.Station!.Eq.Clone();
        await r.Window.PlayFromWelcomeAsync("Footsteps");
        await Check.Eventually(() => r.Station.EqSlot == 4 && !r.Station.Eq.SequenceEqual(old), "Footsteps plays");
        await r.Window.PlayFromWelcomeAsync("Film");
        await Task.Delay(400);
        await r.Window.PlayFromWelcomeAsync(null);
        await Check.Eventually(() => r.Station.EqSlot == 2 && r.Station.Eq.SequenceEqual(old), "the old curve and sound mode");

    });

    [Test] static Task ExistingUsersAreNotWelcomed() => Run("""{"TrayHintShown":true}""", _ => { }, async r =>
    {
        await r.Connected();
        await Task.Delay(200);
        Check.True(r.Window.Welcome == null, "no welcome");
    });

    [Test] static Task ComparingKeepsTheCurveAndIsNeverSaved() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.SetBand(0, 7);
        await r.Window.CompareAsync(true); // sends the edit first
        Check.True(r.Station!.EqSlot == 0 && r.Station.Eq[0] == 34, "flat plays, curve kept");
        await Task.Delay(3200); // longer than the pause before saving
        Check.Equal(0, r.Station.Saves, "saves while comparing");
        Check.Equal(7.0, r.Window.EqValue(0), "still on screen");
        await r.Window.CompareAsync(false);
        await Check.Eventually(() => r.Station.EqSlot == 4 && r.Station.Saves == 1, "back, then saved");
        await r.Window.CompareAsync(true);
        r.Window.ForceClose();
        await Check.Eventually(() => r.Station.EqSlot == 4, "closing ends the comparison");
    });

    [Test] static Task UndoGoesBackToThePresetBefore() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        var first = w.PresetList.Items.OfType<Presets.EqPreset>().First();
        w.PresetList.SelectedItem = first;
        await Check.Eventually(() => w.EqValue(0) == first.HardwareGains[0] && w.PresetTitle.Text == first.Name, "played");
        w.SetBand(0, -8);
        Check.Equal(first.Name + " (edited)", w.PresetTitle.Text);
        w.UndoBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check.True(w.EqValue(0) == first.HardwareGains[0] && w.PresetTitle.Text == first.Name && w.PresetList.SelectedItem == first, "edit undone");
        w.UndoBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check.True(w.PresetList.SelectedItem == null && !w.UndoBtn.IsEnabled && w.RedoBtn.IsEnabled, "before the preset");
        await Check.Eventually(() => r.Station!.Eq[0] == 24, "sent"); // +2 dB, what the simulated base station started with
    });

    [Test] static Task AnEditJustBeforeClosingIsKept() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.SetBand(9, -4);
        r.Window.ForceClose();
        await Check.Eventually(() => r.Station!.Eq[9] == 12 && r.Station.Saves == 1, "sent and saved");
    });

    [Test] static Task TheTrayMenuAndTooltipFollowTheHeadset() => Run("{}", r => WritePreset("Tray & test", 2), async r =>
    {
        Check.True(r.Window.TrayText().Contains("not connected"), "before connecting: " + r.Window.TrayText());
        await r.Connected();
        r.Window.PresetList.Items.OfType<Presets.EqPreset>().First(x => x.Name == "Tray & test").IsFavorite = true;
        await Check.Eventually(() => r.Window.TrayText().Contains("Volume 50%"), "volume in the tooltip");
        Check.True(r.Window.TrayText() is { Length: < 128 } t && t.Contains("Headset 75% · spare 100%"), r.Window.TrayText());

        using var menu = new System.Windows.Forms.ContextMenuStrip();
        System.Windows.Forms.ToolStripMenuItem Item(string text)
        {
            r.Window.FillTrayMenu(menu.Items);
            return menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().First(i => i.Text == text);
        }
        Check.True(Item("Noise canceling").Checked && Item("Transparency").Enabled, "ANC ticked");
        Item("Transparency").PerformClick();
        await Check.Eventually(() => r.Station!.Noise == 1, "transparency sent");
        Item("Tray && test").PerformClick();
        await Check.Eventually(() => r.Station!.Eq[0] == 24 && Item("Tray && test").Checked, "favourite played");
        r.Station!.HeadsetOn = false;
        r.Station.Push(0xB7, 6, 8, 1);
        await Check.Eventually(() => !Item("Transparency").Enabled && r.Window.TrayText().Contains("Headset is off"), "headset off");
    });

    [Test] static Task FavouritesThatAreNotListedAreKept() => Run("""{"Favorites":["Game|Some old one"],"LastPreset":"Star me"}""", r => WritePreset("Star me", 1), async r =>
    {
        await r.Connected();
        var p = r.Window.PresetList.Items.OfType<Presets.EqPreset>().First(x => x.Name == "Star me");
        p.IsFavorite = true;
        r.Window.OnFavoriteClick(new System.Windows.Controls.Primitives.ToggleButton { DataContext = p }, new());
        Check.Equal("Game|Some old one,My presets|Star me", string.Join(",", AppSettings.Load().Favorites));
        File.Delete(p.FilePath!);
    });

    [Test] static Task DamagedSettingsAreKeptAside() => Run("{ this is not json", _ => { }, async r =>
    {
        await r.Connected();
        Check.True(File.Exists(Path.Combine(AppEnv.DataDir, "settings.json.unreadable")), "old file kept");
        Check.True(r.Window.Notices.TextOf("defaults")?.Contains("settings.json.unreadable") == true, "and said so");
        File.Delete(ErrorLog.FilePath); // the damage itself is logged
    });

    private static string SettingsFile => Path.Combine(AppEnv.DataDir, "settings.json");
    private static FileStream InUse() => File.Open(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None);

    [Test] static Task SettingsInUseForAMomentAtTheStartAreReadAfterIt() => Run(GameTests.Settings, r => r.BeforeStart = () =>
    {
        var scanner = InUse();
        _ = Task.Delay(250).ContinueWith(_ => scanner.Dispose(), TaskScheduler.Default);
    }, async r =>
    {
        await r.Connected();
        Check.True(r.Window.Games.Count == 4 && !r.Window.Notices.IsShown("defaults"), "read");
        r.Window.PopupCheck.IsChecked = false;
        Check.True(File.ReadAllText(SettingsFile).Contains("Alpha"), "and still there after a change");
    });

    [Test] static Task SettingsThatStayInUseAreKeptBeforeTheyAreReplaced()
    {
        FileStream? scanner = null;
        return Run(GameTests.Settings, r => r.BeforeStart = () => scanner = InUse(), async r =>
        {
            using var _ = scanner;
            await r.Connected();
            Check.True(r.Window.Games.Count == 0 && r.Window.Notices.IsShown("defaults"), "started without them, and said so");
            r.Window.PopupCheck.IsChecked = false;
            Check.True(r.Window.Notices.IsShown("settings"), "nothing can be saved yet, and that is said too");
            scanner!.Dispose();
            Check.True(File.ReadAllText(SettingsFile).Contains("Alpha"), "the old file is untouched");
            r.Window.PopupCheck.IsChecked = true;
            Check.True(File.ReadAllText(SettingsFile + ".unreadable").Contains("Alpha"), "kept beside the new one");
            Check.True(!File.ReadAllText(SettingsFile).Contains("Alpha"), "the new one is saved");
            File.Delete(ErrorLog.FilePath);
        });
    }

    // ---- What was made is not lost ----------------------------------------------------------------

    private static void Undo(MainWindow w) => w.UndoBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    [Test] static Task AnEqMadeWhileUnpluggedCanBeGotBack() => Run("{}", r => r.Station = null, async r =>
    {
        var (w, s) = (r.Window, new SimulatedStation());
        var before = (byte[])s.Eq.Clone();
        for (int i = 0; i < 10; i++) w.SetBand(i, i - 4);
        r.Station = s;
        await r.Connected();
        Check.True(w.EqValue(9) != 5 && s.Eq.SequenceEqual(before), "connecting shows the base station's own and changes nothing");
        Undo(w);
        await Check.Eventually(() => w.EqValue(9) == 5 && s.Eq[9] == 30 && s.Eq[0] == 12, "undo brings the finished curve back, and plays it");
    });

    [Test] static Task APresetPickedWhileUnpluggedCanBeGotBack() => Run("{}", r => r.Station = null, async r =>
    {
        var w = r.Window;
        w.PresetList.SelectedItem = w.PresetList.Items.OfType<Presets.EqPreset>().First(p => p.Name == "Deep bass");
        await Ui.Idle(300);
        r.Station = new SimulatedStation();
        await r.Connected();
        Undo(w);
        Check.Equal("Deep bass", w.PresetTitle.Text);
        await Check.Eventually(() => GameTests.Plays(r.Station, "Deep bass"), "plays");
    });

    [Test] static Task AnEqLostToAPowerCutCanBeGotBack() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        var saved = (byte[])s.Eq.Clone();
        for (int i = 0; i < 10; i++) w.SetBand(i, i - 4);
        await Check.Eventually(() => s.Eq[9] == 30, "sent");
        s.Unplug(); // before it was saved
        s.Eq = saved;
        await Check.Eventually(() => w.ConnText.Text != "Connected", "noticed");
        await r.Connected();
        Undo(w);
        Check.Equal(5.0, w.EqValue(9), "undo brings the finished curve back");
    });

    [Test] static Task ConnectingLeavesNothingToUndo() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        Check.True(!r.Window.UndoBtn.IsEnabled, "nobody changed anything");
    });

    [Test] static async Task TheWindowIsNeededForWhatIsSwitchedOn()
    {
        const string off = "\"VolumeBridge\":false,\"LowBatteryAlert\":false";
        foreach (var (settings, needed) in new[] { (off, false), ("\"VolumeBridge\":false", true), (off + ",\"MixDial\":true", true), (off + ",\"ScreenOffMinutes\":5", true) })
            await Run("{" + settings + "}", _ => { }, r => { Check.Equal(needed, r.Window.NeededInTray, settings); return Task.CompletedTask; });
        await Run("{" + off + "}", _ => { }, r =>
        {
            r.Window.MoveMix(-30);
            Check.True(r.Window.NeededInTray, "or games and chat would jump back to their own levels");
            return Task.CompletedTask;
        });
    }

    [Test] static Task TheVolumeFollowsTheDialAtOnce() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        s.TurnKnob(30);
        await Check.Eventually(() => Math.Abs(w.VolSlider.Value - Audio.VolumeBridge.RawToPercent(30)) < 1, "read after the first turn");
        await Task.Delay(100);
        s.ReplyDelayMs = _ => 300; // a slow reading must neither hold the number up nor turn it back
        for (int raw = 29; raw >= 20; raw--)
        {
            s.TurnKnob(raw);
            await Task.Delay(40);
            Check.True(Math.Abs(w.VolSlider.Value - Audio.VolumeBridge.RawToPercent(raw)) < 1, $"at {raw}: shows {w.VolSlider.Value}");
        }
    });

    [Test] static Task OutputGainLeavesTheVolumeAlone() => Run("{}", r => { r.Station!.Gain = 1; r.Station.Volume = 10; }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        w.GainHigh.IsChecked = true;
        await Check.Eventually(() => s.Gain == 2, "high");
        w.GainLow.IsChecked = true;
        w.GainHigh.IsChecked = true;
        w.GainLow.IsChecked = true;
        await Task.Delay(500);
        Check.True(s.Gain == 1 && s.Volume == 10, $"the last choice wins, and the volume stays: gain {s.Gain}, volume {s.Volume}");
    });

    [Test] static Task ABackupThatCouldNotBeWrittenIsMadeLaterFromTheFirstValues() => Run("{}", r => r.Station = null, async r =>
    {
        // No room: the data folder is below a file for a while, so nothing in it can be read or written.
        var (w, dir, file) = (r.Window, AppEnv.DataDir, Path.Combine(AppEnv.DataDir, "full"));
        var s = new SimulatedStation { Gain = 1, Sidetone = 2 };
        File.WriteAllText(file, "");
        AppEnv.DataDir = Path.Combine(file, "x");
        try
        {
            r.Station = s;
            await r.Connected();
            Check.True(w.BackupText.Text.Contains("couldn't be backed up yet"), w.BackupText.Text);
            w.GainHigh.IsChecked = w.St0.IsChecked = true;
            w.SetBand(0, 7);
            await Check.Eventually(() => s is { Gain: 2, Sidetone: 0 } && s.Eq[0] == 34, "changed");
            await Task.Delay(1100);
            s.Push(0xB5, 4, 1, 8); // makes it read everything again
            await Task.Delay(600);
        }
        finally { AppEnv.DataDir = dir; }
        s.Push(0xB5, 4, 1, 8);
        await Check.Eventually(() => HeadsetBackup.Load(0x12E0) != null, "written as soon as there is room");
        var b = HeadsetBackup.Load(0x12E0)!;
        Check.True(b is { Gain: 1, Sidetone: 2 } && b.CustomEq![0] == 2, $"what the headset had first, not gain {b.Gain}, sidetone {b.Sidetone}, EQ {string.Join(" ", b.CustomEq ?? [])}");
        await Check.Eventually(() => w.BackupText.Text.StartsWith("BaseDeck backed up"), "said");
        File.Delete(ErrorLog.FilePath);
    });

    // ---- Short interruptions and quick clicks ----------------------------------------------------------

    private static async Task Drop(Rig r)
    {
        r.Station!.Unplug(); // for a moment, and with its power still on
        await Check.Eventually(() => r.Window.ConnText.Text != "Connected", "gone");
        await r.Connected();
    }

    [Test] static Task AComparisonDoesNotOutliveAShortUsbDropout() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        await w.CompareAsync(true);
        Check.Equal(0, s.EqSlot, "without EQ");
        await Drop(r);
        await Check.Eventually(() => s.EqSlot == 4 && w.SmCustom.IsChecked == true && w.CompareBtn is { IsEnabled: true, Content: "Hear it without EQ" }, "the own EQ again");
        await Drop(r);
        Check.Equal(1, s.Written.Count(x => x.Payload[0] == StationProtocol.EqSlot && x.Payload[1] == 4), "only once");
        w.SmFlat.IsChecked = true;
        await Check.Eventually(() => s.EqSlot == 0, "Flat");
        await Drop(r);
        await Ui.Idle(300);
        Check.True(s.EqSlot == 0 && w.SmFlat.IsChecked == true, "chosen for good, it stays");
    });

    [Test] static Task AComparisonDoesNotOutliveACrash() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        string file = Path.Combine(AppEnv.DataDir, "settings.json");
        await r.Window.CompareAsync(true);
        string left = File.ReadAllText(file);
        r.Window.ForceClose();
        Check.Equal(4, r.Station!.EqSlot, "closing ends it");
        Check.True(!AppSettings.Load().ComparingWithoutEq, "and that is known");
        File.WriteAllText(file, left);
        r.Station = new SimulatedStation { EqSlot = 0 };
        r.Window = r.NewWindow();
        await r.Connected();
        await Check.Eventually(() => r.Station.EqSlot == 4 && r.Window.SmCustom.IsChecked == true && !AppSettings.Load().ComparingWithoutEq, "the own EQ again");
    });

    [Test] static Task AButtonPressedWhileConnectingIsNotMissed()
    {
        SimulatedStation s = null!;
        return Run("{}", r =>
        {
            s = r.Station!;
            // Pressed after its settings were read, and before connecting is over.
            s.Corrupt = (op, x) => { if (op == StationProtocol.SonarFlag && s.Noise == 2) { s.Noise = 1; s.Push(StationProtocol.Noise, 1); } return x; };
        }, async r =>
        {
            await r.Connected();
            await Check.Eventually(() => r.Window.NcTr.IsChecked == true, "shown");
        });
    }

    [Test] static Task AnEqChangedJustBeforeAShortUsbDropoutIsSaved() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        r.Window.SetBand(4, 6);
        await Check.Eventually(() => s.Eq[4] == 32, "sent");
        await Drop(r);
        Check.True(s.Eq[4] == 32 && s.Saves == 0, "it still has it, unsaved");
        await Check.Eventually(() => s.Saves == 1, "saved", 9000);
    });

    [Test] static Task TheLastOfTwoQuickClicksOnSoundModesPlays() => Ui.Run(async () =>
    {
        var lost = new List<string>();
        foreach (var (write, gap) in new[] { (20, 40), (80, 40), (150, 120), (300, 120) })
        {
            var (r, s) = (new Rig(), new SimulatedStation());
            r.Station = s;
            await r.Start();
            await r.Connected();
            s.WriteMs = write; // a slow port
            r.Window.SetBand(4, 7);
            await Task.Delay(130);
            r.Window.SmFocus.IsChecked = true;
            await Task.Delay(gap);
            r.Window.SmCustom.IsChecked = true;
            await Task.Delay(1000 + 8 * write);
            if (s.EqSlot != 4 || r.Window.SmCustom.IsChecked != true) lost.Add($"{write} ms per write, {gap} ms between the clicks: slot {s.EqSlot}");
            r.Window.ForceClose();
        }
        Check.Equal("", string.Join("; ", lost), "Custom EQ clicked last, but not playing");
    });

    [Test] static Task TheNewestCurveComesBackAfterAQuickComparison() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        s.WriteMs = 200;
        w.SetBand(4, 5);
        await Task.Delay(140);
        w.SetBand(4, 6); // while the first is on its way
        await Task.Delay(140);
        await w.CompareAsync(true);
        Check.True(s.EqSlot == 0 && (string)w.CompareBtn.Content == "Back to your EQ", $"compares: slot {s.EqSlot}");
        await w.CompareAsync(false);
        Check.True(s.EqSlot == 4 && s.Eq[4] == 32, $"back with the newest: slot {s.EqSlot}, {s.Eq[4]}");
    });

    // ---- Answers that come late --------------------------------------------------------------------------

    private static byte[] Zeros(byte op, byte[] x)
    {
        if (op == StationProtocol.Status) x[0x08] = x[0x0A] = x[0x0B] = x[0x0C] = 0;
        return x;
    }
    private static bool HasItsOwn(HeadsetBackup? b) => b is { Noise: NoiseMode.Anc, Transparency: 6, MicLed: 7, AutoOff: 5 };

    /// <summary>Right after it links the headset's settings read as zero, which is also what "Off" and "Never" look like.</summary>
    [Test] static Task ConnectingWhileTheHeadsetLinksWaitsForItsSettings()
    {
        bool early = true;
        return Run("{}", r => r.Station!.Corrupt = (op, x) => early ? Zeros(op, x) : x, async r =>
        {
            var w = r.Window;
            await r.Connected();
            Check.True(w.NcOff.IsChecked != true && HeadsetBackup.Load(0x12E0) is { Noise: null, AutoOff: null, MicLed: null, Transparency: null }, "not taken for Off");
            early = false;
            await Check.Eventually(() => w.NcAnc.IsChecked == true && w.AutoOffSlider.Value == 5 && w.LedSlider.Value == 7, "read again by itself");
            Check.True(HasItsOwn(HeadsetBackup.Load(0x12E0)), "kept as the old settings");
        });
    }

    [Test] static Task AHeadsetSwitchedOnAfterTheFirstLaunchIsBackedUpAsItIs()
    {
        bool early = false;
        return Run("{}", r => { r.Station!.HeadsetOn = false; r.Station.Corrupt = (op, x) => early ? Zeros(op, x) : x; }, async r =>
        {
            await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "off");
            await Task.Delay(300);
            early = true;
            r.Station!.HeadsetOn = true;
            r.Station.Push(0xB5, 4, 1, 8);
            await r.Connected();
            early = false;
            await Check.Eventually(() => HeadsetBackup.Load(0x12E0)?.Noise != null, "backed up");
            Check.True(HasItsOwn(HeadsetBackup.Load(0x12E0)), "with the real settings");
        });
    }

    /// <summary>Half an answer three times in a row, as from a base station that takes its time to start; then all is well.</summary>
    [Test] static Task ABaseStationThatAnswersLateIsUsedOnceItDoes()
    {
        bool slow = true;
        return Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = true; r.Station.ReplyDelayMs = op => slow && op == StationProtocol.Station ? -1 : 2; }, async r =>
        {
            var w = r.Window;
            await Check.Eventually(() => w.Notices.IsShown("model"), "says that it only reads", 20_000);
            await Task.Delay(1500); // until connecting is over
            Check.True(!w.VolSlider.IsEnabled && !w.Notices.IsShown("dial"), "nothing can be changed");
            slow = false;
            await w.PollBatteryAsync();
            await Check.Eventually(() => w.VolSlider.IsEnabled && w.NcAnc.IsEnabled && !w.Notices.IsShown("model"), "usable by itself, and the message is gone");
            await Check.Eventually(() => w.Notices.IsShown("dial"), "and asks what is asked when connecting");
        });
    }

    // ---- The dial without GG -----------------------------------------------------------------------------

    [Test] static Task ADialThatMixesForNobodyIsSaidSo() => Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = true; }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        await Check.Eventually(() => w.Notices.IsShown("dial"), "asked");
        Press(w, "Leave it");
        Check.True(w.DialNote.Text.Contains("does nothing"), w.DialNote.Text);
        r.Gg = true;
        await w.PollBatteryAsync();
        Check.True(!w.DialNote.Text.Contains("does nothing"), "with GG it works: " + w.DialNote.Text);
        r.Gg = false;
        await w.PollBatteryAsync();
        w.DialVolume.IsChecked = true;
        await Check.Eventually(() => !s.ChatMix && !w.DialNote.Text.Contains("does nothing"), "nor as a volume dial");
        w.DialMix.IsChecked = true; // offered without GG too
        await Check.Eventually(() => s.ChatMix && w.DialNote.Text.Contains("does nothing"), "said again");
    });

    [Test] static Task TheDialGgLeftCanBeUsedForBaseDecksMix() => Run("{}", r => { r.Station!.SonarMode = r.Station.ChatMix = true; }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        await Check.Eventually(() => w.Notices.IsShown("dial"), "asked");
        Press(w, "Use it for BaseDeck's mix");
        await Check.Eventually(() => w.PageMix.DialStatus.Text.StartsWith("On."), "ours");
        s.TurnMix(100, 30);
        await Check.Eventually(() => w.MixPosition == -70, "mixes");
        Check.True(AppSettings.Load().MixDial && !w.Notices.IsShown("dial") && !w.DialNote.Text.Contains("does nothing"), "remembered: " + w.DialNote.Text);
    });

    [Test] static Task PuttingTheOldSettingsBackIsSaidOnThePage() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.ShowPage(w.TabSettings);
        await Ui.Idle(300);
        var said = new List<string>();
        void Heard(string s) => said.Add(s);
        Speech.Said += Heard;
        await w.RestoreBackupAsync();
        await Ui.Idle(200);
        Speech.Said -= Heard;
        Check.True(w.Notices.IsShown("backup") && said.Contains("Original headset settings restored."), "shown and spoken: " + string.Join(" | ", said));
    });

    [Test] static Task AReadThatWindowsAbortsReconnects() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Station!.AbortReads(events: true);
        await Check.Eventually(() => r.Window.ConnText.Text != "Connected", "noticed", 3000);
        await r.Connected();
        r.Station.TurnKnob(10);
        await Check.Eventually(() => r.Window.VolSlider.Value == VolumeBridge.RawToPercent(10), "events arrive again");
    });

    [Test] static Task WhoeverAsksForAReadingGetsOneFromAfterThat() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        await Task.Delay(500);
        var (w, s) = (r.Window, r.Station!);
        s.ReplyDelayMs = _ => 100;
        var first = w.RefreshStateAsync();
        long asked = Environment.TickCount64;
        s.Written.Clear();
        // The first reading has its answer about the sound settings, and goes on to the next question.
        await Check.Eventually(() => s.Written.Any(x => x.Payload[0] == StationProtocol.SonarFlag), "the first reading is under way");
        Check.True(!first.IsCompleted, "still reading");
        s.Sidetone = 3;
        await w.RefreshStateAsync();
        Check.True(w.St3.IsChecked == true, "what is shown is from after the second one asked");
        await first;
    });

    /// <summary>What was changed is still in the base station, but not in its flash: that is made up for at the next connection.</summary>
    [Test] static Task ASaveThatIsCutShortIsMadeUpFor() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);

        // The cable is pulled while the save is on its way.
        w.St3.IsChecked = true;
        await Check.Eventually(() => s.Sidetone == 3, "changed");
        s.WriteMs = 4000;
        await Task.Delay(SaveSchedule.Quiet + TimeSpan.FromMilliseconds(700));
        s.Unplug();
        await Check.Eventually(() => w.ConnText.Text != "Connected", "noticed");
        Check.Equal(0, s.Saves, "it didn't get there");
        s.WriteMs = 0;
        await r.Connected();
        await Check.Eventually(() => s.Saves == 1, "saved after connecting", 40_000);
    });

    [Test] static Task ASaveThatDoesNotFitBeforeSleepIsMadeUpFor() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        w.St3.IsChecked = true;
        await Check.Eventually(() => s.Sidetone == 3, "changed");
        await Task.Delay(300); // the save is planned, and not due yet
        s.WriteMs = 4000;
        await w.PauseAsync("The PC is going to sleep", MainWindow.PauseReason.Sleep, budgetMs: 150);
        Check.Equal(0, s.Saves, "there was no time");
        s.WriteMs = 0;
        await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await r.Connected();
        await Check.Eventually(() => s.Saves == 1, "saved after waking up", 10_000);
    });
}

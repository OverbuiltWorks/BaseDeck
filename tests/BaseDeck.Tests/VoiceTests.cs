using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using BaseDeck.Sound;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The way of the voice from a microphone to other programs, with simulated devices only.</summary>
internal static class VoiceTests
{
    private const string Mic = SimulatedVoice.HeadsetMicrophone, Cable = SimulatedVoice.CableInput, Headset = SimulatedVoice.HeadsetOutput;
    private static VoiceSettings Standard => new(new VoicePreferences());

    // ---- Which devices --------------------------------------------------------------------------------------------------

    [Test] static void TheRightCableIsFoundAndNeverFedIntoItself()
    {
        var d = new SimulatedVoice();
        Check.Equal(Cable, VoiceDevices.Output(d.Outputs(), null)?.Id, "the usual input of VB-CABLE, not the one with 16 channels");
        Check.Equal(SimulatedVoice.CableOutput, VoiceDevices.FarEnd(VoiceDevices.Output(d.Outputs(), null)!, d.Microphones())?.Id, "what to choose in Discord");
        Check.True(VoiceDevices.UsableMicrophones(d.Microphones()).All(m => !m.IsCable), "the cable isn't offered as a microphone");
        Check.True(VoiceDevices.Microphone(d.Microphones(), SimulatedVoice.CableOutput) == null, "nor used when a settings file asks for it");
        Check.True(VoiceDevices.Output(d.Outputs(), Headset) == null, "the voice isn't played into the headset");
        Check.Equal(Mic, VoiceDevices.Microphone(d.Microphones(), null)?.Id, "the headset's microphone");
        Check.True(VoiceDevices.Output(new SimulatedVoice(cable: false).Outputs(), null) == null, "no cable, no guess");

        var renamed = new SoundDevice("x", "My voice", "VB-Audio Virtual Cable");
        Check.True(VoiceDevices.Output([renamed], null) == renamed, "found by its hardware when it was renamed");
        var meeter = new SoundDevice("m", "VoiceMeeter Input", "VB-Audio VoiceMeeter VAIO");
        Check.True(VoiceDevices.Output([meeter], null) == null && VoiceDevices.Output([meeter], "m") == meeter, "VoiceMeeter only when it is chosen");
    }

    // ---- Moving sound ---------------------------------------------------------------------------------------------------

    /// <summary>A pipe with a clock that is moved by hand.</summary>
    private sealed class Bench
    {
        public readonly SimulatedVoice Devices = new(realTime: false);
        public readonly VoicePipe Pipe;
        public double Now;
        public Bench(VoiceChain? chain) => Pipe = new(Devices.OpenMicrophone(Mic), Devices.OpenOutput(Cable), chain, () => (long)(Now * 1000));
        public void Run(double seconds) { for (double end = Now + seconds - 0.001; Now < end; Now += 0.01) { Devices.Advance(0.01); Pipe.Pump(); } }
        public List<float> Played => Devices.Played[Cable];
    }

    [Test] static void SoundArrivesWithoutGapsWhenTheClocksDiffer()
    {
        foreach (double ppm in new[] { 300.0, -300 })
        {
            var b = new Bench(null);
            b.Devices.MicrophoneSpeed = 1 + ppm / 1e6;
            b.Devices.Hears = n => 0.5f * MathF.Sin((float)(n % 480 * 2 * Math.PI / 480));
            b.Run(1);
            b.Played.Clear();
            for (int minute = 0; minute < 10; minute++)
            {
                b.Run(60);
                double jump = 0;
                for (int i = 1; i < b.Played.Count; i++) jump = Math.Max(jump, Math.Abs(b.Played[i] - b.Played[i - 1]));
                Check.True(jump < 0.0068, $"a clean 100 Hz tone after {minute + 1} minutes at {ppm} ppm (largest step {jump:0.0000})");
                b.Played.Clear();
            }
            Check.Equal(0, b.Pipe.Buffer.RanEmpty + b.Pipe.Buffer.Skipped, "gaps");
        }
    }

    [Test] static void AClickArrivesInTheTimeThatIsPromised()
    {
        double Delay(bool gate)
        {
            var b = new Bench(new VoiceChain(new(new VoicePreferences { NoiseRemoval = 0, EvenLoudness = false, Gate = gate })));
            const int Click = 9_600; // early: the gate starts open and closes when nobody speaks
            b.Devices.Hears = n => n == Click ? 0.8f : 0;
            b.Run(1);
            int at = b.Played.FindIndex(x => Math.Abs(x) > 0.2);
            Check.True(at > 0, "the click arrives");
            return (at - Click) / 48.0;
        }
        // The simulated output has 30 ms of its own waiting.
        double ms = Delay(false), gated = Delay(true);
        Console.WriteLine($"      {ms:0} ms from microphone to cable, {gated:0} with silence between words, without what Windows and the cable add");
        Check.True(ms is > 20 and < 90, $"delay {ms:0} ms");
        // The microphone page promises 0.1 to 0.2 seconds, and another 0.05 with this.
        Check.Equal(50, Gate.LookaheadMs, "how far the gate looks ahead");
        Check.True(gated - ms is > 45 and < 55, $"delay {gated:0} ms with silence between words");
    }

    [Test] static void ADeviceThatFallsSilentIsNoticed()
    {
        var b = new Bench(null);
        b.Run(1);
        b.Devices.Stalled = true;
        b.Run(1.5);
        Check.Equal(SoundProblem.Gone, ProblemOf(() => b.Run(1)), "microphone");
        var c = new Bench(null);
        c.Run(1);
        c.Devices.OutputSpeed = 0;
        Check.Equal(SoundProblem.Gone, ProblemOf(() => c.Run(3)), "output");

        static SoundProblem? ProblemOf(Action a) { try { a(); return null; } catch (SoundDeviceException e) { return e.Problem; } }
    }

    // ---- Keeping it going -----------------------------------------------------------------------------------------------

    private static async Task Engine(SimulatedVoice d, Func<VoiceEngine, Task> test)
    {
        using var e = new VoiceEngine(d) { Hurry = 0.05 };
        await test(e);
        e.Dispose();
        Check.Equal(0, d.OpenMicrophones + d.OpenOutputs, "devices left open");
    }

    private static Task Becomes(VoiceEngine e, VoiceState state) => Check.Eventually(() => e.State == state, $"{state} (is {e.State})", 8000);

    [Test] static async Task NoMicrophoneIsOpenedUntilItIsSwitchedOn()
    {
        var d = new SimulatedVoice();
        using var own = new VoiceEngine(d) { Hurry = 0.05 };
        own.Use(Standard);
        own.DevicesChanged();
        own.TakeLevels();
        await Task.Delay(300);
        Check.Equal(0, d.MicrophonesOpened, "while off");
        own.Start(null, null, Standard);
        await Becomes(own, VoiceState.On);
        await Check.Eventually(() => d.Played.TryGetValue(Cable, out var p) && p.Count > 24_000, "sound in the cable");
        Check.Equal(1, d.OpenMicrophones, "microphones open while on");
        own.Stop();
        Check.Equal(VoiceState.Off, own.State, "off at once");
        await Check.Eventually(() => d.OpenMicrophones == 0 && d.OpenOutputs == 0, "closed");
        await Task.Delay(300);
        Check.Equal(1, d.MicrophonesOpened, "and it stays closed");
    }

    [Test] static async Task SwitchingQuicklyNeverLeavesAMicrophoneOpen()
    {
        var d = new SimulatedVoice();
        using var e = new VoiceEngine(d) { Hurry = 0.05 };
        for (int i = 0; i < 30; i++)
        {
            e.Start(null, null, Standard);
            await Task.Delay(i % 5 * 8);
            if (i % 3 == 0) e.Stop();
        }
        e.Start(null, null, Standard);
        await Becomes(e, VoiceState.On);
        e.Stop();
        e.Dispose(); // right after switching off, as when somebody exits
        Check.Equal(0, d.OpenMicrophones + d.OpenOutputs, "devices open once it is disposed");
        Check.Equal(1, d.MostMicrophonesAtOnce, "microphones open at the same time");
    }

    [Test] static async Task WithoutACableTheMicrophoneStaysClosed()
    {
        var d = new SimulatedVoice(cable: false);
        await Engine(d, async e =>
        {
            e.Start(null, null, Standard);
            await Becomes(e, VoiceState.NoCable);
            Check.Equal(0, d.MicrophonesOpened, "microphones opened");
            d.InstallCable();
            e.DevicesChanged();
            await Becomes(e, VoiceState.On);
            Check.Equal(Cable, e.Output?.Id, "output");
        });
    }

    [Test] static async Task UnpluggedAndBackAgain()
    {
        var d = new SimulatedVoice();
        await Engine(d, async e =>
        {
            e.Start(null, null, Standard);
            await Becomes(e, VoiceState.On);
            var microphone = d.MicrophoneList[0];
            d.Unplug(Mic);
            e.DevicesChanged();
            await Becomes(e, VoiceState.NoMicrophone);
            Check.Equal(0, d.OpenMicrophones, "microphones open meanwhile"); // the webcam isn't taken instead
            d.MicrophoneList.Add(microphone);
            e.DevicesChanged();
            await Becomes(e, VoiceState.On);
            d.Unplug(Cable);
            d.OutputList.RemoveAll(o => o.IsCable);
            e.DevicesChanged();
            await Becomes(e, VoiceState.NoCable);
        });
    }

    [Test] static async Task ABlockedOrBusyMicrophoneIsNamedAndTriedAgain()
    {
        foreach (var (problem, state) in new[] { (SoundProblem.Blocked, VoiceState.Blocked), (SoundProblem.InUse, VoiceState.InUse) })
        {
            bool refuse = true;
            var d = new SimulatedVoice { Refuse = id => refuse && id == Mic ? problem : null };
            await Engine(d, async e =>
            {
                e.Start(null, null, Standard);
                await Becomes(e, state);
                refuse = false; // Windows doesn't tell about this
                await Becomes(e, VoiceState.On);
            });
        }
    }

    [Test] static async Task AMicrophoneThatSendsNothingIsNotCalledOn()
    {
        var d = new SimulatedVoice { Stalled = true };
        await Engine(d, async e =>
        {
            var seen = new List<VoiceState>();
            e.Changed += () => { lock (seen) seen.Add(e.State); };
            e.Start(null, null, Standard);
            await Becomes(e, VoiceState.Trouble);
            lock (seen) Check.True(!seen.Contains(VoiceState.On), "never said to be on");
            d.Stalled = false;
            await Becomes(e, VoiceState.On);
        });
    }

    /// <summary>Settings no page can make: more filters than there is memory for.</summary>
    private static VoiceSettings Impossible()
    {
        var s = Standard;
        typeof(VoiceSettings).GetField("Filters")!.SetValue(s, new double[500]);
        return s;
    }

    [Test] static async Task WhenTheProcessingFailsThePlainMicrophoneGoesOn()
    {
        var b = new Bench(new VoiceChain(Impossible()));
        b.Devices.Hears = n => n % 1000 == 7 ? float.NaN : 0.25f;
        b.Run(2);
        Check.True(b.Pipe.Failure != null, "the reason is known");
        Check.True(b.Played.TakeLast(4800).All(x => x is >= 0 and <= 0.26f) && b.Played.TakeLast(4800).Count(x => x > 0.24f) > 4700, "the microphone as it is, without broken samples");

        var d = new SimulatedVoice();
        await Engine(d, async e =>
        {
            e.Start(null, null, Standard);
            await Becomes(e, VoiceState.On);
            Check.True(!e.Plain, "processed");
            e.Use(Impossible());
            await Check.Eventually(() => e.Plain, "falls back");
            Check.Equal(VoiceState.On, e.State, "and goes on");
            e.Start(null, null, Standard);
            await Becomes(e, VoiceState.On);
            Check.True(!e.Plain, "processed again after switching off and on");
        });
        File.Delete(ErrorLog.FilePath); // it was written down, as it should be
    }

    // ---- Hear yourself --------------------------------------------------------------------------------------------------

    [Test] static async Task ARecordingIsPlayedOnTheHeadsetAndNeverSaved()
    {
        var files = Directory.GetFiles(AppEnv.DataDir, "*", SearchOption.AllDirectories).Length;
        var d = new SimulatedVoice(cable: false);
        using var t = new HearYourself(d);
        t.Record(null);
        await Check.Eventually(() => t.State == TestState.Recording && t.Progress > 0.15, "recording");
        t.Stop(); // what was said so far is enough
        await Check.Eventually(() => t.State == TestState.Ready, "ready");
        Check.Equal(0, d.OpenMicrophones, "microphones open after it");
        t.Play(true, Standard);
        await Check.Eventually(() => t.State == TestState.PlayingAfter && t.Progress > 0, "playing");
        await Check.Eventually(() => t.State == TestState.Ready, "to the end", 6000);
        Check.True(d.Played.Keys.Single() == Headset && d.Played[Headset].Any(x => Math.Abs(x) > 0.01f), "heard in the headset only");
        t.Forget();
        d.Played.Clear();
        t.Play(false, Standard);
        await Task.Delay(100);
        Check.True(t.State == TestState.Empty && d.Played.Count == 0, "nothing left to play");
        Check.Equal(files, Directory.GetFiles(AppEnv.DataDir, "*", SearchOption.AllDirectories).Length, "files");
    }

    [Test] static async Task RapidRecordStopForgetCyclesNeverRaceOrLeak()
    {
        var d = new SimulatedVoice(cable: false);
        using var t = new HearYourself(d);
        for (int i = 0; i < 20; i++)
        {
            t.Record(null);
            await Task.Delay(i % 4 * 5);
            if (i % 2 == 0) t.Stop();
            else t.Forget();
        }
        t.Dispose();
        Check.Equal(0, d.OpenMicrophones + d.OpenOutputs, "HearYourself closed all devices cleanly");
        Check.True(d.MostMicrophonesAtOnce <= 1, $"never opened overlapping microphones (saw {d.MostMicrophonesAtOnce})");
    }

    [Test] static async Task ARecordingEndsByItselfAfterEightSeconds()
    {
        var d = new SimulatedVoice(cable: false) { MicrophoneSpeed = 8 };
        using var t = new HearYourself(d);
        t.Record(null);
        await Check.Eventually(() => t.State == TestState.Ready, "ready", 6000);
        Check.Equal(1.0, t.Progress, "all of it");
        Check.Equal(0, d.OpenMicrophones, "microphones open");
    }

    [Test] static async Task ProblemsWhileTestingAreNamed()
    {
        var d = new SimulatedVoice { Refuse = id => id == Mic ? SoundProblem.Blocked : null };
        using var t = new HearYourself(d);
        t.Record(null);
        await Check.Eventually(() => t is { State: TestState.Empty, Problem: VoiceState.Blocked }, "blocked");
        d.Refuse = _ => null;
        t.Record("no-such-microphone");
        await Check.Eventually(() => t is { State: TestState.Empty, Problem: VoiceState.NoMicrophone }, "not there");
        t.Record(null);
        await Check.Eventually(() => t.Progress > 0.1, "records");
        t.Stop();
        await Check.Eventually(() => t is { State: TestState.Ready, Problem: null }, "ready");
        d.Unplug(Headset);
        t.Play(false, Standard);
        await Check.Eventually(() => t is { State: TestState.Ready, NoHeadset: true }, "no headset to play on");
    }

    [Test] static void PlaybackIsNeverLoudAndAsLongAsTheRecording()
    {
        var loud = Enumerable.Range(0, 96_000).Select(i => i % 40 < 20 ? 0.9f : -0.9f).ToArray();
        float v = HearYourself.Volume(loud);
        Check.True(0.9f * v <= HearYourself.LoudestAverage + 1e-4, $"turned down ({v})");
        Check.Equal(1f, HearYourself.Volume(new float[48_000].Select(_ => 0.01f).ToArray()), "never turned up");
        var click = new float[48_000]; click[500] = 1;
        Check.True(HearYourself.Volume(click) <= HearYourself.LoudestPeak, "a single peak counts too");
        var after = HearYourself.Process(loud, Standard);
        Check.Equal(loud.Length, after.Length, "length");
    }

    // ---- Settings -------------------------------------------------------------------------------------------------------

    [Test] static void SettingsSurviveOldAndDamagedFiles()
    {
        foreach (string json in new[] { "{}", """{"Voice":null}""" })
        {
            var s = Load(json);
            Check.True(s.Voice is { On: false, NoiseRemoval: 2, Shape: "Natural", Gate: false, EvenLoudness: true, Microphone: null }, "standard for " + json);
        }
        var bad = Load("""{"Voice":{"NoiseRemoval":99,"Shape":"Robot","Bands":[50,-3]}}""");
        bad.Voice.Clean();
        Check.True(bad.Voice.NoiseRemoval is >= 0 and <= 3 && bad.Voice.Shape == "Natural" && bad.Voice.Bands.Length == 5, "put right");
        var p = new VoicePreferences { Bands = [50, double.NaN, -3], Shape = "radio", NoiseRemoval = -4 };
        p.Clean();
        Check.Equal("""{"On":false,"Used":false,"Microphone":null,"Output":null,"NoiseRemoval":0,"Shape":"Radio","Gate":false,"EvenLoudness":true,"Bands":[9,0,-3,0,0]}""", JsonSerializer.Serialize(p), "cleaned");

        static AppSettings Load(string json) { File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), json); return AppSettings.Load(); }
    }

    // ---- The page -------------------------------------------------------------------------------------------------------

    [Test] static Task ThePageLeadsFromNoCableToBeingHeard() => WindowTests.Run("{}", r => r.Voice = new(cable: false), async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => p.CableText.Text.StartsWith("None found"), "step 1 says what is missing");
        p.GetCableBtn.RaiseEvent(new(Button.ClickEvent));
        Check.Equal("https://vb-audio.com/Cable/", r.Opened.Single(), "opens the maker's page");
        p.OnCheck.IsChecked = true;
        await Check.Eventually(() => p.StateText.Text.Contains("See step 1"), p.StateText.Text);
        Check.Equal(0, r.Voice.MicrophonesOpened, "microphones opened");
        r.Voice.InstallCable();
        r.Voice.ListeningPrograms = ["Discord"];
        r.Audio.RaiseDevicesChanged();
        await Check.Eventually(() => p.StateText.Text.StartsWith("On."), "goes on by itself: " + p.StateText.Text);
        await Check.Eventually(() => p.CableText.Text.Contains("CABLE Input") && p.GetCableBtn.Visibility == Visibility.Collapsed, "step 1 done");
        await Check.Eventually(() => p.FarEndText.Text.StartsWith("CABLE Output"), "step 3 names it");
        await Check.Eventually(() => p.ListenText.Text == "Discord is listening.", "step 3 done");
        await Check.Eventually(() => p.LevelBefore.Value > -40 && p.LevelAfter.Value > -40, "levels move");
        Check.True(r.Window.TrayText().Contains("Voice processing on") && r.Window.TrayText().Length < 128, r.Window.TrayText());
        Check.True(File.ReadAllText(Path.Combine(AppEnv.DataDir, "settings.json")).Contains("\"On\": true"), "remembered");
        p.OnCheck.IsChecked = false;
        await Check.Eventually(() => r.Voice.OpenMicrophones == 0 && p.StateText.Text.StartsWith("Off."), "off");
    });

    [Test] static Task ItGoesOnAtTheNextStartAndTellsOnOtherPagesWhenBlocked() => WindowTests.Run("""{"Voice":{"On":true,"Used":true}}""", r => r.Voice.Refuse = id => id == Mic ? SoundProblem.Blocked : null, async r =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("voice"), "told on the Headset page");
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => !r.Window.Notices.IsShown("voice") && r.Window.PageMic.PrivacyBtn.Visibility == Visibility.Visible, "on the page itself instead");
        r.Window.PageMic.PrivacyBtn.RaiseEvent(new(Button.ClickEvent));
        Check.Equal("ms-settings:privacy-microphone", r.Opened.Single(), "opens Windows' settings");
        r.Voice.Refuse = _ => null;
        await Check.Eventually(() => r.Voice.OpenMicrophones == 1, "on once it is allowed");

        using var menu = new System.Windows.Forms.ContextMenuStrip();
        r.Window.FillTrayMenu(menu.Items);
        var item = menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Single(i => i.Text!.StartsWith("Voice processing"));
        Check.True(item.Checked && menu.Items[^1].Text == "Exit BaseDeck (stops mic routing)", "tray menu");
        item.PerformClick();
        await Check.Eventually(() => r.Voice.OpenMicrophones == 0 && r.Window.PageMic.OnCheck.IsChecked == false, "off from the tray");
    });

    [Test] static Task TheMicrophoneIsClosedWhileThePcSleeps() => WindowTests.Run("""{"Voice":{"On":true}}""", _ => { }, async r =>
    {
        await Check.Eventually(() => r.Voice.OpenMicrophones == 1, "on from the start");
        r.Window.Pause("The PC is going to sleep", MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => r.Voice.OpenMicrophones == 0, "closed");
        await r.Window.ResumeAsync(50, MainWindow.PauseReason.Sleep);
        await Check.Eventually(() => r.Voice.OpenMicrophones == 1, "open again");
        Check.True(r.Window.PageMic.OnCheck.IsChecked == true, "and still switched on");
    });

    [Test] static Task SoundChoicesAreKeptAndUsedAtOnce() => WindowTests.Run("{}", _ => { }, async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        ((RadioButton)p.NoiseHost.Children[3]).IsChecked = true;
        ((RadioButton)p.ShapeHost.Children[2]).IsChecked = true;
        p.GateCheck.IsChecked = true;
        Check.True(p.ShapeNote.Text.StartsWith("Fuller"), "explained");
        await Check.Eventually(() => AppSettings.Load().Voice is { NoiseRemoval: 3, Shape: "Warm", Gate: true }, "saved a moment later");
        Check.Equal(0, r.Voice.MicrophonesOpened, "microphones opened by any of it");
        await Check.Eventually(() => p.MicrophoneBox.Items.Count == 3, "headset, the same by name, webcam");
        p.MicrophoneBox.SelectedIndex = 2;
        p.OutputBox.SelectedItem = p.OutputBox.Items.Cast<object>().Single(o => o.ToString()!.StartsWith("Speakers"));
        Check.Equal("sim-voice-webcam", AppSettings.Load().Voice.Microphone, "microphone saved");
        Check.True(p.OutputNote.Visibility == Visibility.Visible, "warned that this is no cable");
    });

    [Test] static Task HearingYourselfEndsWithThePage() => WindowTests.Run("{}", r => r.Voice = new(cable: false), async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        p.OnRecord(p, new());
        await Check.Eventually(() => r.Voice.OpenMicrophones == 1 && p.LevelBefore.Value > -40, "records");
        Check.True(p.StateText.Text.Contains("only open while recording"), p.StateText.Text);
        r.Window.ShowPage(r.Window.TabHeadset);
        await Check.Eventually(() => r.Voice.OpenMicrophones == 0, "closed when the page is left");
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => !p.AfterBtn.IsEnabled && Equals(p.RecordBtn.Content, "Record 8 seconds"), "and forgotten");
        p.OnRecord(p, new());
        await Check.Eventually(() => p.TestBar.Value > 0.1, "records again");
        p.OnRecord(p, new());
        await Check.Eventually(() => p.AfterBtn.IsEnabled, "enough");
        p.OnPlayAfter(p, new());
        await Check.Eventually(() => p.TestText.Text == "Playing what others hear.", "plays");
        p.OnPlayAfter(p, new());
        await Check.Eventually(() => p.TestText.Text.StartsWith("Compare"), "stopped");
    });

    // ---- What an owner runs into ----------------------------------------------------------------------------------------

    [Test] static Task AHeadsetThatIsOffOrMutedIsNotCalledHeard() => WindowTests.Run("""{"Voice":{"On":true}}""", r => r.Station!.HeadsetOn = false, async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => p.StateText.Text == "On, but the headset is off.", "off: " + p.StateText.Text);
        r.Voice.Hears = _ => 0;
        p.OnRecord(p, new());
        await Check.Eventually(() => p.TestText.Text == "No audio coming through: the headset is off.", "told while recording");
        await Check.Eventually(() => p.TestBar.Value > 0.1, "records");
        p.OnRecord(p, new());
        await Check.Eventually(() => p.TestText.Text == "The recording is silent: the headset is off.", "told afterwards: " + p.TestText.Text);
        r.Station!.HeadsetOn = true;
        r.Station.Push(0xB7, 6, 8, 8);
        await Check.Eventually(() => p.StateText.Text == "On. Other apps can hear you.", "heard again: " + p.StateText.Text);
        Check.True(p.TestText.Text.StartsWith("The recording is silent. Check"), p.TestText.Text);
        r.Station.MicMuted = true;
        r.Station.Push(0xBB, 1);
        await Check.Eventually(() => p.StateText.Text.StartsWith("On, but your microphone is muted"), "muted: " + p.StateText.Text);
    });

    [Test] static Task TheWarningAboutTheCableAsOutputFollowsWindows() => WindowTests.Run("{}", r => r.Voice.DefaultId = Cable, async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => p.WrongOutput.Visibility == Visibility.Visible, "warned");
        r.Voice.DefaultId = Headset;
        r.Audio.SetDefault(Headset);
        await Check.Eventually(() => p.WrongOutput.Visibility == Visibility.Collapsed, "gone as soon as it is put right");
        // Everything through VoiceMeeter is how VoiceMeeter is meant to be used.
        r.Voice.OutputList.Add(new("meeter", "VoiceMeeter Input (VB-Audio VoiceMeeter VAIO)", "VB-Audio VoiceMeeter VAIO"));
        r.Voice.DefaultId = "meeter";
        r.Audio.SetDefault("meeter");
        await Task.Delay(800);
        Check.True(p.WrongOutput.Visibility == Visibility.Collapsed, "no warning about VoiceMeeter");
    });

    [Test] static Task SwitchedOffAfterUseItSaysThatTheCableIsSilent() => WindowTests.Run("""{"Voice":{"On":true,"Used":true}}""", _ => { }, async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => p.StateText.Text.StartsWith("On."), "on");
        p.OnCheck.IsChecked = false;
        await Check.Eventually(() => p.StateText.Text.Contains("hear nothing"), p.StateText.Text);
    });

    /// <summary>Discord stays set to the cable when the PC restarts, but BaseDeck doesn't start by itself unless it was told to.</summary>
    [Test] static Task WhoeverSendsTheVoiceLearnsThatBaseDeckMustStartWithWindows() => WindowTests.Run("{}", _ => { }, async r =>
    {
        var (w, p) = (r.Window, r.Window.PageMic);
        w.ShowPage(w.TabMic);
        await Ui.Idle(200);
        Check.True(!p.StartPanel.IsVisible, "nothing to say while it is off");
        var said = new List<string>();
        void Heard(string s) => said.Add(s);
        Speech.Said += Heard;
        p.OnCheck.IsChecked = true;
        await Ui.Idle();
        Speech.Said -= Heard;
        Check.True(p.StartPanel.IsVisible && said.Any(s => s.Contains("After a restart")), "said: " + string.Join(" | ", said));
        p.StartBtn.RaiseEvent(new(Button.ClickEvent));
        await Check.Eventually(() => !p.StartPanel.IsVisible && w.StartupCheck.IsChecked == true, "one click");
        w.StartupCheck.IsChecked = false;
        await Check.Eventually(() => p.StartPanel.IsVisible, "and again when that is taken back");
        p.ShowStart(false, "Turned off in Windows.");
        Check.True(p.StartText.Text.EndsWith("Turned off in Windows."), "with the reason, if there is one");
        p.OnCheck.IsChecked = false;
        await Check.Eventually(() => !p.StartPanel.IsVisible, "gone with the voice");
    });

    [Test] static Task ABlockedRecordingOffersTheSettingsToo() => WindowTests.Run("{}", r => r.Voice.Refuse = id => id == Mic ? SoundProblem.Blocked : null, async r =>
    {
        var p = r.Window.PageMic;
        r.Window.ShowPage(r.Window.TabMic);
        p.OnRecord(p, new());
        await Check.Eventually(() => p.TestPrivacyBtn.Visibility == Visibility.Visible, "the button");
        p.TestPrivacyBtn.RaiseEvent(new(Button.ClickEvent));
        Check.Equal("ms-settings:privacy-microphone", r.Opened.Single(), "opens Windows' settings");
        r.Voice.Refuse = _ => null;
        p.OnRecord(p, new());
        await Check.Eventually(() => p.TestPrivacyBtn.Visibility == Visibility.Collapsed && p.TestBar.Value > 0, "gone once it records");
    });

    [Test] static Task AVoiceLeftOnThatCannotStartIsToldFromTheTrayOnce() => WindowTests.Run("""{"Voice":{"On":true,"Used":true}}""", r => r.Voice.Refuse = id => id == Mic ? SoundProblem.Blocked : null, async r =>
    {
        await Check.Eventually(() => r.Window.VoiceAlarm?.StartsWith("Windows is blocking") == true, "told although it never worked in this session");
        WindowTests.Press(r.Window, "Turn off");
        await Check.Eventually(() => !r.Window.Notices.IsShown("voice") && r.Window.VoiceEngine!.State == VoiceState.Off, "and the message can be ended where it is shown");
    });

    [Test] static Task APcStartedWithoutTheHeadsetIsNoAlarm() => WindowTests.Run("""{"Voice":{"On":true,"Used":true}}""", r => { r.Voice.Unplug(Mic); r.Voice.Unplug(Headset); }, async r =>
    {
        await Check.Eventually(() => r.Window.VoiceEngine!.State == VoiceState.NoMicrophone, "waits");
        await Task.Delay(1000);
        Check.True(r.Window.VoiceAlarm == null, "no balloon: " + r.Window.VoiceAlarm);
    });

    [Test] static Task NothingIsAskedForAMinimisedWindow() => WindowTests.Run("""{"Voice":{"On":true}}""", _ => { }, async r =>
    {
        r.Window.ShowPage(r.Window.TabMic);
        await Check.Eventually(() => r.Voice.ListenersAsked > 0 && r.Window.PageMic.LevelBefore.Value > -40, "live while it is seen");
        r.Window.WindowState = WindowState.Minimized;
        await Task.Delay(300);
        int asked = r.Voice.ListenersAsked;
        Check.Equal(r.Window.PageMic.LevelBefore.Minimum, r.Window.PageMic.LevelBefore.Value, "level");
        await Task.Delay(2500);
        Check.Equal(asked, r.Voice.ListenersAsked, "questions to Windows meanwhile");
        Check.Equal(1, r.Voice.OpenMicrophones, "the voice goes on");
        r.Window.WindowState = WindowState.Normal;
        await Check.Eventually(() => r.Voice.ListenersAsked > asked, "live again");
    });

    [Test] static async Task AMissingSoundServiceIsNotTakenForAMissingCable()
    {
        await Ui.Run(async () =>
        {
            var r = new WindowTests.Rig();
            r.Voice.ServiceDown = true;
            await r.Start();
            var p = r.Window.PageMic;
            r.Window.ShowPage(r.Window.TabMic);
            await Check.Eventually(() => p.CableText.Text.StartsWith("Windows Audio"), p.CableText.Text);
            Check.True(p.GetCableBtn.Visibility == Visibility.Collapsed, "nobody is sent to install one");
            r.Voice.ServiceDown = false;
            r.Audio.RaiseDevicesChanged();
            await Check.Eventually(() => p.CableText.Text.StartsWith("Found"), "found once it answers");
            r.Window.ForceClose();
        });
        File.Delete(ErrorLog.FilePath); // it was written down, as it should be
    }

    /// <summary>Windows' list of outputs takes as long as the test wants.</summary>
    private sealed class SlowOutputs(SimulatedVoice inner) : IVoiceDevices
    {
        public readonly ManualResetEventSlim Asked = new(false), Answer = new(false);
        public SoundDevice[] Microphones() => inner.Microphones();
        public SoundDevice[] Outputs() { Asked.Set(); Answer.Wait(5000); return []; }
        public string? DefaultOutput() => inner.DefaultOutput();
        public IMicrophoneStream OpenMicrophone(string id) => inner.OpenMicrophone(id);
        public IOutputStream OpenOutput(string id) => inner.OpenOutput(id);
        public string[] Listeners(string microphoneId) => inner.Listeners(microphoneId);
        public IDisposable? BoostThread() => inner.BoostThread();
    }

    [Test] static async Task APlaybackThatWasEndedSaysNothingAboutTheNextRecording()
    {
        var d = new SlowOutputs(new SimulatedVoice(cable: false));
        using var t = new HearYourself(d);
        t.Record(null);
        await Task.Delay(900);
        t.Stop();
        await Check.Eventually(() => t.State == TestState.Ready, "a recording");
        t.Play(processed: false, new VoiceSettings(new VoicePreferences()));
        Check.True(d.Asked.Wait(5000), "looks for the headset");
        t.Record(null);
        d.Answer.Set();
        await Check.Eventually(() => t.Progress > 0, "records");
        Check.True(t is { State: TestState.Recording, NoHeadset: false }, "no word about the headset's output while recording");
    }
}

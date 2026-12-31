using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using BaseDeck.Device;
using BaseDeck.Input;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Global hotkeys: how they are written, registered and given back, recorded, and what they do.</summary>
internal static class HotkeyTests
{
    private static Hotkey K(string text) => Hotkey.TryParse(text, out var k) ? k : throw new Exception("not a hotkey: " + text);

    // ---- How they are written -------------------------------------------------------------------

    [Test] static void TextAndKeysMeanTheSame()
    {
        foreach (var (text, key, modifiers) in new[]
        {
            ("Ctrl+Alt+M", 0x4D, HotkeyModifiers.Ctrl | HotkeyModifiers.Alt), ("Ctrl+Shift+7", 0x37, HotkeyModifiers.Ctrl | HotkeyModifiers.Shift), ("Alt+F9", 0x78, HotkeyModifiers.Alt),
            ("F13", 0x7C, HotkeyModifiers.None), ("Ctrl+Alt+Shift+PageUp", 0x21, HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Shift), ("Ctrl+Alt+Num5", 0x65, HotkeyModifiers.Ctrl | HotkeyModifiers.Alt),
            ("Ctrl+Alt+Plus", 0xBB, HotkeyModifiers.Ctrl | HotkeyModifiers.Alt),
        })
        {
            Check.Equal(new Hotkey(modifiers, key), K(text), text);
            Check.Equal(text, K(text).ToString());
        }
        Check.Equal(K("Ctrl+Alt+M"), K(" alt + CONTROL + m "), "written by hand");
    }

    [Test] static void WhatWouldBreakOtherProgramsIsRefused()
    {
        foreach (var bad in new[] { null, "", "+", "M", "Ctrl+", "Ctrl+C", "Shift+A", "Alt+Space", "F5", "Shift+Ctrl+Num4", "Ctrl+Alt+F12", "F12", "Alt+F4", "Ctrl+Ctrl+M", "Win+Alt+M", "Ctrl+Alt+Escape", "Ctrl+Alt+M+N", "Ctrl+Alt", "Ctrl+Alt+€" })
            Check.True(!Hotkey.TryParse(bad, out _), $"refused: {bad}");
        Check.True(new Hotkey(HotkeyModifiers.Ctrl, 'C').Problem!.Contains("two of Ctrl, Alt, and Shift"), "and explained");
        Check.True(new Hotkey((HotkeyModifiers)8 | HotkeyModifiers.Ctrl, 'M').Problem != null, "no Windows key");
        Check.Equal(null, K("Ctrl+Shift+F13").Types(), "types nothing");
        Check.Equal(null, K("Ctrl+Alt+F9").Types(), "nor does this");
    }

    // ---- Registering ----------------------------------------------------------------------------

    private static string Name(HotkeyAction a) => HotkeyCard.NameOf(a);

    [Test] static void AChoiceThatDoesNotWorkCostsNothing()
    {
        var host = new SimulatedHotkeys();
        host.Taken.Add(K("Ctrl+Alt+T"));
        var saved = new Dictionary<string, string> { ["MicMute"] = "Ctrl+Alt+M", ["NextPreset"] = "Ctrl+C", ["FromTheFuture"] = "Ctrl+Alt+Z" };
        var pressed = new List<HotkeyAction>();
        using var set = new HotkeySet(host, saved);
        set.Pressed += pressed.Add;
        Check.True(set.Any && set[HotkeyAction.MicMute] == K("Ctrl+Alt+M") && set[HotkeyAction.NextPreset] == null && host.Registered.Count == 1, "only what is usable");
        Check.True(host.Press(K("Ctrl+Alt+M")) && pressed.SequenceEqual([HotkeyAction.MicMute]), "pressed");

        Check.True(set.Choose(HotkeyAction.MicMute, K("Ctrl+Alt+T"), Name)!.Contains("Another app already uses Ctrl+Alt+T"), "another program's");
        Check.True(set[HotkeyAction.MicMute] == K("Ctrl+Alt+M") && host.Press(K("Ctrl+Alt+M")), "the old one still works");
        Check.True(set.Choose(HotkeyAction.NextPreset, K("Ctrl+Alt+M"), Name)!.Contains("\"Mute or unmute mic\""), "our own");
        Check.True(set.Choose(HotkeyAction.NextPreset, new Hotkey(HotkeyModifiers.Ctrl, 'C'), Name) != null, "unusable");
        Check.Equal(null, set.Choose(HotkeyAction.MicMute, K("Ctrl+Shift+M"), Name));
        Check.True(!host.Press(K("Ctrl+Alt+M")) && host.Press(K("Ctrl+Shift+M")) && host.Registered.Count == 1, "changed: the old keys are free");
        Check.Equal(null, set.Choose(HotkeyAction.MicMute, K("Ctrl+Shift+M"), Name), "the same again");
        Check.Equal(null, set.Choose(HotkeyAction.MicMute, null, Name));
        Check.True(host.Registered.Count == 0 && !set.Any && !saved.ContainsKey("MicMute") && saved["FromTheFuture"] == "Ctrl+Alt+Z", "removed; what isn't ours stays");
    }

    [Test] static void KeysAnotherProgramHasAreTriedAgainLater()
    {
        var host = new SimulatedHotkeys();
        host.Taken.Add(K("Ctrl+Alt+N"));
        using var set = new HotkeySet(host, new Dictionary<string, string> { ["NoiseControl"] = "Ctrl+Alt+N", ["MicMute"] = "Ctrl+Alt+M" });
        Check.True(set.IsTaken(HotkeyAction.NoiseControl) && !set.IsTaken(HotkeyAction.MicMute) && !set.IsTaken(HotkeyAction.MixToChat), "known");
        host.Taken.Clear();
        set.Retry();
        Check.True(!set.IsTaken(HotkeyAction.NoiseControl) && host.Press(K("Ctrl+Alt+N")), "works once they are free");

        int pressed = 0;
        set.Pressed += _ => pressed++;
        set.Suspend();
        Check.True(host.Registered.Count == 0 && !host.Press(K("Ctrl+Alt+M")) && !set.IsTaken(HotkeyAction.MicMute), "all free while new ones are recorded");
        Check.Equal(null, set.Choose(HotkeyAction.MixToChat, K("Ctrl+Alt+Right"), Name));
        Check.Equal(0, host.Registered.Count, "also after a choice");
        set.Resume();
        Check.True(host.Registered.Count == 3 && host.Press(K("Ctrl+Alt+Right")) && pressed == 1, "and back");
        set.Dispose();
        Check.True(host.Registered.Count == 0 && host.Disposed, "given back at the end");
        set.Resume(); set.Retry(); set.Dispose();
        Check.Equal(0, host.Registered.Count, "for good");
    }

    /// <summary>The one test with Windows' real hotkeys, with keys no keyboard has.</summary>
    [Test] static Task WindowsTellsOfConflictsAndGetsTheKeysBack() => Ui.Run(async () =>
    {
        var keys = K("Ctrl+Alt+Shift+F23");
        var other = K("Ctrl+Alt+Shift+F24");
        using var one = new WindowsHotkeys();
        using var two = new WindowsHotkeys();
        var pressed = new List<int>();
        one.Pressed += pressed.Add;
        Check.True(one.Register(1, keys, repeats: false), "free");
        Check.True(!two.Register(1, keys, repeats: false), "taken by another window");
        Check.True(!one.Register(2, keys, repeats: false), "or by another action");
        PostMessageW(one.Handle, 0x0312, 1, 0);
        PostMessageW(one.Handle, 0x0312, 2, 0);
        await Ui.Idle(50);
        Check.True(pressed.SequenceEqual([1]), "only what is registered counts");
        Check.True(one.Register(1, other, repeats: true) && two.Register(1, keys, repeats: false), "changing gives the old keys back");
        one.Dispose();
        Check.True(two.Register(2, other, repeats: false), "and so does the end");
        two.Dispose();
        using var three = new WindowsHotkeys();
        Check.True(three.Register(1, keys, false) && three.Register(2, other, false), "nothing is left behind");
        Check.Equal("", File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath) : "", "error.log");
    });

    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, nint w, nint l);

    // ---- In the window --------------------------------------------------------------------------

    private static Task Window(string settings, Func<WindowTests.Rig, SimulatedHotkeys, List<(string Title, string Text)>, Task> test, Action<WindowTests.Rig>? setup = null)
    {
        var host = new SimulatedHotkeys();
        return WindowTests.Run(settings, r => { r.Hotkeys = host; setup?.Invoke(r); }, async r =>
        {
            var told = new List<(string, string)>();
            r.Window.HotkeyTold = (title, text) => told.Add((title, text));
            await test(r, host, told);
            r.Window.ForceClose();
            Check.True(host.Registered.Count == 0 && host.Disposed, "given back when BaseDeck closes");
        });
    }

    private const string All = """
        {"LowBatteryAlert":false,"VolumeBridge":false,"Hotkeys":{"NextPreset":"Ctrl+Alt+Right","PreviousPreset":"Ctrl+Alt+Left","MicMute":"Ctrl+Alt+M","NoiseControl":"Ctrl+Alt+N","MixToGame":"Ctrl+Alt+Down","MixToChat":"Ctrl+Alt+Up"},
         "Favorites":["BaseDeck|Warm","BaseDeck|Footsteps"]}
        """;

    [Test] static Task NoneIsSetUntilSomebodyChoosesOne() => Window("{}", (r, host, _) =>
    {
        Check.True(host.Registered.Count == 0 && r.Window.HotkeysCard.KeysButton(HotkeyAction.MicMute).Content is "Not set", "no keys are taken unasked");
        return Task.CompletedTask;
    });

    [Test] static Task EachDoesWhatItSays() => Window(All, async (r, host, told) =>
    {
        var w = r.Window;
        Check.True(w.NeededInTray, "closing the window must not end them");
        host.Press(K("Ctrl+Alt+Right"));
        Check.True(told[^1].Text.Contains("isn't connected") || w.ConnText.Text == "Connected", "before the base station is there: " + told[^1]);
        await r.Connected();

        host.Press(K("Ctrl+Alt+Right"));
        string first = told[^1].Text;
        await Check.Eventually(() => w.PresetTitle.Text == first, "a favorite plays");
        host.Press(K("Ctrl+Alt+Right"));
        string second = told[^1].Text;
        Check.True(new[] { first, second }.Order().SequenceEqual(["Footsteps", "Warm"]), $"{first}, {second}");
        host.Press(K("Ctrl+Alt+Left"));
        Check.Equal(first, told[^1].Text, "and back");
        await Check.Eventually(() => w.PresetTitle.Text == first && r.Station!.EqSlot == 4, "on the headset");

        host.Press(K("Ctrl+Alt+M"));
        Check.True(told[^1] == ("Microphone", "Muted") && r.Audio.Input!.Muted == true, "muted");
        host.Press(K("Ctrl+Alt+M"));
        Check.True(told[^1] == ("Microphone", "On") && r.Audio.Input!.Muted == false, "on again");

        foreach (var expected in w.NcAnc.IsChecked == true ? new[] { NoiseMode.Transparency, NoiseMode.Anc } : [NoiseMode.Anc, NoiseMode.Transparency])
        {
            host.Press(K("Ctrl+Alt+N"));
            await Check.Eventually(() => r.Station!.Noise == (int)expected, $"{expected}");
        }

        host.Press(K("Ctrl+Alt+Up")); host.Press(K("Ctrl+Alt+Up"));
        Check.True(w.MixPosition == 20 && told[^1].Text == "20% toward chat", told[^1].Text);
        w.MoveMix(-7);
        host.Press(K("Ctrl+Alt+Down"));
        Check.Equal(-10, w.MixPosition, "the next full step");
        for (int i = 0; i < 30; i++) host.Press(K("Ctrl+Alt+Down"));
        Check.True(w.MixPosition == -100 && told[^1].Text == "100% toward game", "and not beyond the end");
        w.MoveMix(0);

        w.Pause("The PC is going to sleep", MainWindow.PauseReason.Sleep);
        int before = told.Count;
        host.Press(K("Ctrl+Alt+M"));
        Check.True(told.Count == before && r.Audio.Input!.Muted == false, "nothing while asleep");
    });

    [Test] static Task WhatCannotBeDoneIsSaid() => Window(All, async (r, host, told) =>
    {
        await r.Connected();
        r.Station!.MicMuted = true;
        r.Station.Push(0xBB, 1);
        await Check.Eventually(() => r.Window.MicMutedText.Text.Contains("headset"), "muted there");
        host.Press(K("Ctrl+Alt+M"));
        Check.True(told[^1].Text.Contains("Press its mute button") && r.Audio.Input!.Muted == false, told[^1].Text);
        r.Station.HeadsetOn = false;
        r.Station.Push(0xB7, 6, 8, 1);
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "off");
        host.Press(K("Ctrl+Alt+N"));
        Check.Equal("Turn the headset on first.", told[^1].Text);
    });

    [Test] static Task WithAnotherHeadsetTheOnesThatRunThroughWindowsWork() => Window(All, async (r, host, told) =>
    {
        await r.Connected();
        host.Press(K("Ctrl+Alt+N"));
        Check.True(told[^1].Text.Contains("Only works with"), "not this one");
        host.Press(K("Ctrl+Alt+Right"));
        Check.True(told[^1].Text.Contains("Only works with"), "nor this");
        host.Press(K("Ctrl+Alt+Up"));
        Check.Equal(10, r.Window.MixPosition);
        host.Press(K("Ctrl+Alt+M"));
        Check.True(told[^1] == ("Microphone", "Muted") && r.Audio.Input!.Muted == true, "muted in Windows: " + told[^1]);
        Check.True(r.Bus!.Headsets[0].Commands.IsEmpty, "nothing is sent to it");
    }, r => { r.Station = null; r.Audio.InputModel = 0x2232; r.Bus = new Device.Models.SimulatedBus(Device.Models.SimulatedHeadset.Demo("nova5")); });

    [Test] static async Task TheMicrophoneOfTheShownHeadsetIsTheOneThatIsMuted()
    {
        foreach (var (demo, _) in Device.Models.SimulatedHeadset.Demos)
        {
            var id = Device.Models.SimulatedHeadset.Demo(demo).Model.Id;
            await Window(All, async (r, host, told) =>
            {
                await r.Connected();
                host.Press(K("Ctrl+Alt+M"));
                Check.True(r.Audio.Input!.Muted == true && told[^1].Text == "Muted", $"{demo} ({id:X4}): {told[^1].Text}");
            }, r =>
            {
                var h = Device.Models.SimulatedHeadset.Demo(demo);
                if (demo == "omni") h.Answer("b0 00 00 01 00 3f 62 08 00 02 0a 05 00 08 08 03"); // muted on the headset otherwise, which no hotkey can undo
                (r.Station, r.Audio.InputModel, r.Bus) = (null, id, new Device.Models.SimulatedBus(h));
            });
        }
        // Another headset's microphone, such as a Nova Pro Wireless' that is still listed, is left alone.
        await Window(All, async (r, host, told) =>
        {
            await r.Connected();
            host.Press(K("Ctrl+Alt+M"));
            Check.True(r.Audio.Input!.Muted == false && told[^1].Text.Contains("doesn't list"), told[^1].Text);
        }, r => { r.Station = null; r.Bus = new Device.Models.SimulatedBus(Device.Models.SimulatedHeadset.Demo("nova5")); });
    }

    [Test] static void AnotherHeadsetMeansAnotherMicrophoneAtOnce()
    {
        var audio = new Audio.SimulatedAudio();
        using var level = new Audio.MicLevel(audio);
        Check.True(level.Muted == false, "the Nova Pro Wireless'");
        var old = audio.Input!;
        level.Model = 0x2232;
        Check.Equal(1, old.Disposals, "let go of");
        Check.Equal(null, level.Muted, "not taken for the other one's");
        audio.Input = new("nova5", "Microphone (Arctis Nova 5)") { Holds = true };
        audio.InputModel = 0x2232;
        level.Model = null;
        level.Model = 0x2232;
        level.SetMuted(true);
        Check.True(audio.Input.Muted == true && old.Muted == false, "without waiting for the next look");
        // What Windows says about the device decides, for microphones as for outputs.
        Check.True(Audio.WindowsAudio.IsHeadset(@"{1}.USB\VID_1038&PID_2232&MI_00\7&1", "Microphone", 0x2232) && !Audio.WindowsAudio.IsHeadset(@"{1}.USB\VID_1038&PID_2232&MI_00\7&1", "Microphone"), "found by its own id only");
    }

    [Test] static Task KeysAreRecordedOnTheSettingsPage() => Window("""{"Hotkeys":{"NoiseControl":"Ctrl+Alt+N"}}""", async (r, host, told) =>
    {
        var w = r.Window;
        var card = w.HotkeysCard;
        w.ShowPage(w.TabSettings);
        await Ui.Idle();
        void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        const ModifierKeys CtrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
        var keys = card.KeysButton(HotkeyAction.MicMute);
        Check.Equal("Ctrl+Alt+N", card.KeysButton(HotkeyAction.NoiseControl).Content);
        Check.True(card.ClearButton(HotkeyAction.MicMute).Visibility != Visibility.Visible && card.ClearButton(HotkeyAction.NoiseControl).IsVisible, "remove only what is there");

        Click(keys);
        Check.True(card.Recording == HotkeyAction.MicMute && keys.Content is "Press keys…" && host.Registered.Count == 0, "listening, with the others out of the way");
        card.Record(Key.LeftCtrl, ModifierKeys.Control);
        card.Record(Key.LeftAlt, CtrlAlt);
        Check.True(card.Recording != null, "waits for the last key");
        card.Record(Key.C, ModifierKeys.Control);
        Check.True(card.Recording != null && card.Status.Text.Contains("two of Ctrl, Alt, and Shift"), "explained, and still listening");
        card.Record(Key.N, CtrlAlt);
        Check.True(card.Recording != null && card.Status.Text.Contains("Switch ANC / Transparency"), "in use here: " + card.Status.Text);
        host.Taken.Add(K("Ctrl+Alt+T"));
        card.Record(Key.T, CtrlAlt);
        Check.True(card.Recording != null && card.Status.Text.Contains("Another app"), "in use elsewhere");
        card.Record(Key.M, CtrlAlt | ModifierKeys.Windows);
        Check.True(card.Recording != null && card.Status.Text.Contains("Windows key"), "not with that");
        card.Record(Key.F9, CtrlAlt);
        Check.True(card.Recording == null && keys.Content is "Ctrl+Alt+F9" && card.Status.Text == "Ctrl+Alt+F9 is set.", card.Status.Text);
        Check.True(host.Registered.Count == 2 && AppSettings.Load().Hotkeys["MicMute"] == "Ctrl+Alt+F9", "works and is remembered");
        host.Press(K("Ctrl+Alt+F9"));
        Check.Equal("Microphone", told[^1].Title);

        Click(keys);
        card.Record(Key.Escape, ModifierKeys.None);
        Check.True(card.Recording == null && keys.Content is "Ctrl+Alt+F9" && host.Registered.Count == 2, "Esc changes nothing");
        Click(keys);
        w.ShowPage(w.TabHeadset);
        await Ui.Idle();
        Check.True(card.Recording == null && host.Registered.Count == 2, "nor does going to another page");
        w.ShowPage(w.TabSettings);
        await Ui.Idle();
        Click(keys);
        card.Record(Key.Back, ModifierKeys.None);
        Check.True(keys.Content is "Not set" && card.Recording == null && host.Registered.Count == 1, "Backspace removes it");
        Click(card.ClearButton(HotkeyAction.NoiseControl));
        Check.True(host.Registered.Count == 0 && AppSettings.Load().Hotkeys.Count == 0, "and so does the button");
    });

    [Test] static Task AConflictFromTheLastStartIsShown()
    {
        var host = new SimulatedHotkeys();
        host.Taken.Add(K("Ctrl+Alt+N"));
        return WindowTests.Run("""{"Hotkeys":{"NoiseControl":"Ctrl+Alt+N"}}""", r => r.Hotkeys = host, async r =>
        {
            r.Window.ShowPage(r.Window.TabSettings);
            await Ui.Idle();
            Check.True(r.Window.HotkeysCard.Status.Text.Contains("Ctrl+Alt+N isn't working because another app uses it"), r.Window.HotkeysCard.Status.Text);
            Check.Equal("Ctrl+Alt+N", AppSettings.Load().Hotkeys["NoiseControl"], "the choice is kept");
            host.Taken.Clear(); // the other app was closed
            r.Window.ShowPage(r.Window.TabHeadset);
            await Ui.Idle();
            r.Window.ShowPage(r.Window.TabSettings);
            await Ui.Idle();
            Check.True(host.Press(K("Ctrl+Alt+N")), "works now");
            Check.True(r.Window.HotkeysCard.Status.Text == "" && !r.Window.HotkeysCard.Status.IsVisible, "and is no longer said not to: " + r.Window.HotkeysCard.Status.Text);
        });
    }
}

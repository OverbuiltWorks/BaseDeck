using BaseDeck.UI;

namespace BaseDeck.Tests;

internal static class TrayTests
{
    [Test] static async Task StartingTwiceShowsTheFirst()
    {
        string name = $"BaseDeck.Tests.{Guid.NewGuid():N}";
        int shown = 0, quit = 0;
        // Each start is a thread of its own here: a mutex belongs to the thread that took it.
        Task<(SingleInstance.Result, SingleInstance?)> Start(bool ask) => Task.Factory.StartNew(() =>
        {
            var r = SingleInstance.Claim(name, ask, () => Interlocked.Increment(ref shown), () => Interlocked.Increment(ref quit), out var held);
            return (r, held);
        }, TaskCreationOptions.LongRunning);

        var (first, held) = await Start(true);
        Check.Equal(SingleInstance.Result.First, first);
        Check.Equal(SingleInstance.Result.OtherShown, (await Start(true)).Item1);
        await Check.Eventually(() => shown == 1, "first window shown");
        await Start(ask: false);
        await Start(ask: true);
        await Check.Eventually(() => shown == 2, "shown again");
        await Task.Delay(100);
        Check.Equal(2, shown, "the start at sign-in doesn't open a window");
        Check.True(!SingleInstance.AskToQuit(name, TimeSpan.FromMilliseconds(200)), "still running");
        Check.Equal(1, quit, "asked to quit");
        held!.Dispose();
        Check.True(SingleInstance.AskToQuit(name, TimeSpan.FromMilliseconds(200)), "gone");
    }

    [Test] static void AnOlderVersionThatCannotAnswerIsNoticed()
    {
        string name = $"BaseDeck.Tests.{Guid.NewGuid():N}";
        using var old = new Mutex(false, name);
        Check.Equal(SingleInstance.Result.OtherSilent, SingleInstance.Claim(name, true, () => { }, () => { }, out var held));
        Check.True(!SingleInstance.AskToQuit(name, TimeSpan.FromMilliseconds(200)), "can't be asked to quit");
        Check.True(held == null, "nothing held");
    }

    [Test] static void LowBatteryIsSaidOncePerLevel()
    {
        var a = new BatteryAlert();
        Check.Equal(null, a.Check(50, null, true, false));
        Check.True(a.Check(25, 100, true, false)!.Contains("spare battery in the base station is at 100%"), "25 %, with a charged spare");
        Check.Equal(null, a.Check(25, 100, true, false), "again");
        Check.True(a.Check(12, null, true, false)!.StartsWith("12%"), "12 %");
        Check.Equal(null, a.Check(25, null, true, false), "wobble");
        Check.Equal(null, a.Check(0, null, false, false), "headset off");
        Check.Equal(null, a.Check(12, null, true, true), "charging");
        Check.True(a.Check(12, null, true, false) != null, "after charging it may be said again");
        Check.Equal(null, a.Check(100, null, true, false), "swapped");
        Check.True(a.Check(25, 12, true, false)!.Contains("Plug in"), "an empty spare isn't recommended");
    }

    [Test] static void StartupProblemsAreNamed()
    {
        const string me = @"C:\Apps\BaseDeck.exe";
        string Cmd(string exe) => $"\"{exe}\" --minimized";
        Check.Equal(null, Install.RunKeyStart.ProblemOf(null, [3], me), "not set");
        Check.Equal(null, Install.RunKeyStart.ProblemOf(Cmd(me.ToUpper()), [2, 0], me), "fine");
        Check.True(Install.RunKeyStart.ProblemOf(Cmd(me), [3, 0], me)!.Contains("Task Manager"), "turned off");
        Check.True(Install.RunKeyStart.ProblemOf(Cmd(@"D:\Old\BaseDeck.exe"), null, me)!.Contains(@"D:\Old\BaseDeck.exe"), "another copy");
    }

    [Test] static void ThePopUpOpensWhereTheIconIs()
    {
        static string At(int left, int top, int right, int bottom, (int, int)? pointer, bool rightToLeft = false)
        {
            var c = TrayFlyout.CornerOf(new(left, top, right, bottom), pointer, rightToLeft);
            return (c.Top ? "top " : "bottom ") + (c.Left ? "left" : "right");
        }
        Check.Equal("bottom right", At(0, 0, 1920, 1032, (1700, 1050)), "Windows 11");
        Check.Equal("bottom left", At(0, 0, 1920, 1032, (150, 1050), true), "Arabic or Hebrew");
        Check.Equal("top right", At(0, 40, 1920, 1080, (1700, 10)), "taskbar at the top");
        Check.Equal("bottom left", At(60, 0, 1920, 1080, (20, 1000)), "taskbar on the left");
        Check.Equal("bottom right", At(-1920, 0, 0, 1032, (-100, 1040)), "a second screen on the left");
        // Opened with the keyboard: the pointer can be anywhere.
        Check.Equal("bottom right", At(0, 0, 1920, 1032, (100, 100)), "pointer in some window");
        Check.Equal("bottom left", At(0, 0, 1920, 1032, (1800, 100), true), "the same from right to left");
        Check.Equal("bottom right", At(0, 0, 1920, 1032, null), "no pointer");
    }

    [Test] static Task ThePopUpSaysWhatTheMuteButtonDoes() => Ui.Run(async () =>
    {
        var f = new UI.TrayFlyout();
        Ui.ShowOffScreen(f);
        foreach (bool muted in new[] { false, true })
        {
            f.Update(new UI.FlyoutState { Station = true, HeadsetOn = true, VolumeAvailable = true, Muted = muted, Volume = 100 });
            await Ui.Idle();
            Check.Equal(muted ? "Unmute sound" : "Mute sound", System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(f.MuteBtn).GetName());
            Check.Equal(muted ? "Muted" : "100%", f.VolText.Text);
            var text = new System.Windows.Controls.TextBlock { Text = f.VolText.Text, FontSize = f.VolText.FontSize, FontWeight = f.VolText.FontWeight, FontFamily = f.VolText.FontFamily };
            text.Measure(new(1000, 1000));
            Check.True(text.DesiredSize.Width <= f.VolText.ActualWidth + 0.5, $"\"{text.Text}\" is {text.DesiredSize.Width:0} wide, there is room for {f.VolText.ActualWidth:0}");
        }
        f.ForceClose();
    });

    [Test] static Task ThePopUpSaysItsNameAndOnlyWhatChanged() => Ui.Run(async () =>
    {
        var f = new TrayFlyout();
        Ui.ShowOffScreen(f);
        var s = new FlyoutState { Station = true, HeadsetOn = true, Noise = Device.NoiseMode.Transparency, Sidetone = 1, Volume = 50, VolumeAvailable = true, Favorites = [("a", "A")], ActiveKey = "a" };
        f.Update(s);
        await Ui.Idle();
        int chosen = 0, asked = 0;
        foreach (var b in AccessTests.All<System.Windows.Controls.RadioButton>(f)) b.Checked += (_, _) => chosen++;
        f.NoiseRequested += _ => asked++;
        f.SidetoneRequested += _ => asked++;
        for (int i = 0; i < 10; i++) f.Update(s);
        Check.Equal(0, chosen, "choices made again without a change");
        f.Update(s with { Noise = Device.NoiseMode.Anc, Sidetone = 3 });
        Check.True(chosen == 2 && asked == 0 && f.NcAnc.IsChecked == true && f.NcTr.IsChecked == false && f.St3.IsChecked == true && f.St1.IsChecked == false, "a change is shown, and nothing asked for");
        f.Update(s with { Noise = null, Sidetone = null });
        Check.True(!new[] { f.NcOff, f.NcTr, f.NcAnc, f.St0, f.St1, f.St2, f.St3 }.Any(b => b.IsChecked == true), "nothing chosen while it isn't known");
        Check.Equal("BaseDeck", System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(f).GetName(), "name of the window");
        f.ForceClose();
    });

    [Test] static Task ThePopUpFitsOnTheScreenWithManyFavourites() => Ui.Run(async () =>
    {
        var f = new UI.TrayFlyout();
        Ui.ShowOffScreen(f);
        f.Update(new UI.FlyoutState { Station = true, HeadsetOn = true, Battery = 75, Favorites = [("a|b", "One")] });
        await Ui.Idle();
        f.LimitHeight(566); // 1366 x 768 at 125%; it took this PC's own screen first
        await Ui.Idle();
        double small = f.ActualHeight;
        Check.Equal(0.0, f.Scroll.ScrollableHeight, "nothing to scroll");
        f.Update(new UI.FlyoutState { Station = true, HeadsetOn = true, Battery = 75, Favorites = Enumerable.Range(0, 40).Select(i => ("k" + i, "Favourite " + i)).ToList() });
        await Ui.Idle();
        f.LimitHeight(566);
        await Ui.Idle();
        Check.True(f.ActualHeight > small && f.ActualHeight <= 542, $"{f.ActualHeight:0} high");
        Check.True(f.Scroll.ScrollableHeight > 0, "the rest scrolls");
        double bottom = f.BatteryPanel.TransformToAncestor(f).Transform(new(0, f.BatteryPanel.ActualHeight)).Y;
        Check.True(bottom <= f.ActualHeight, "the battery stays in view");
        f.ForceClose();
    });

    [Test] static Task TrayMenuReusesCachedBoldFontWithoutLeaking() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        r.Window.FillTrayMenu(menu.Items);
        var firstFont = menu.Items[0].Font;
        Check.True(firstFont.Bold, "Open BaseDeck item is bold");
        for (int i = 0; i < 10; i++)
        {
            r.Window.FillTrayMenu(menu.Items);
            Check.True(ReferenceEquals(firstFont, menu.Items[0].Font), $"opening #{i + 2} reused cached bold Font instead of leaking a new GDI handle");
        }
    });
}

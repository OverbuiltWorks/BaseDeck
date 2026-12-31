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

    // ---- The battery as a number ----------------------------------------------------------------

    private static System.Drawing.Color At(System.Drawing.Bitmap b, double x, double y) => b.GetPixel((int)(b.Width * x), (int)(b.Height * y));

    [Test] static void TheTrayIconShowsTheBatteryAsANumber()
    {
        foreach (int size in new[] { 16, 20, 24, 32, 48 })
        {
            using (var plain = TrayIcon.Create(size)) Check.Equal(size, plain.Width, "standard icon");
            var seen = new HashSet<string>();
            for (int level = 0; level <= 100; level++)
                foreach (bool charging in new[] { false, true })
                {
                    using var bmp = TrayIcon.DrawBattery(level, charging, size);
                    var back = charging ? TrayIcon.ChargingBack : level <= 15 ? TrayIcon.LowBack : level <= 30 ? TrayIcon.GettingLowBack : TrayIcon.UsualBack;
                    Check.Equal(back.ToArgb(), At(bmp, 0.5, 0.02).ToArgb(), $"{level}% at {size}: what the colour says");
                    Check.True(bmp.GetPixel(0, 0).A < 128, "round corners");
                    // Everything inside the tile: a number that is cut off could be another one.
                    for (int i = 1; i < size - 1; i++) Check.True(bmp.GetPixel(i, 0).ToArgb() == back.ToArgb() || bmp.GetPixel(i, 0).A < 255 || charging, $"{level}% at {size} px doesn't touch the top");
                    var pixels = new System.Text.StringBuilder();
                    for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) pixels.Append(bmp.GetPixel(x, y).ToArgb()).Append(',');
                    Check.True(seen.Add(pixels.ToString()), $"{level}%{(charging ? " charging" : "")} at {size} px looks like no other");
                }
        }
        using var beyond = TrayIcon.DrawBattery(250, false, 16);
        Check.Equal(16, beyond.Width, "nonsense draws 100 instead of failing");
        Check.True(TrayIcon.TraySize() is >= 16 and <= 128, $"this PC's size: {TrayIcon.TraySize()}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint which);

    [Test] static void ALongSessionLeavesNoIconsBehind()
    {
        static (uint Gdi, uint User) Handles() { var me = System.Diagnostics.Process.GetCurrentProcess().Handle; return (GetGuiResources(me, 0), GetGuiResources(me, 1)); }
        System.Drawing.Icon? shown = null;
        int changes = 0, size = 16;
        using var tray = new TrayBatteryIcon(i => { shown = i; changes++; }, () => size);
        tray.Show(50, false);
        tray.Show(null, false);
        var before = Handles();
        for (int i = 0; i < 3000; i++) // months of battery levels; without cleaning up this alone would reach Windows' limit of 10,000
        {
            size = i % 500 < 250 ? 16 : 24;
            tray.Show(i % 7 == 0 ? null : i % 101, i % 3 == 0);
        }
        var after = Handles();
        Check.True(after.Gdi <= before.Gdi + 10 && after.User <= before.User + 5, $"GDI {before.Gdi} to {after.Gdi}, USER {before.User} to {after.User}");
        changes = 0;
        tray.Show(42, false); tray.Show(42, false); tray.Show(42, false);
        Check.Equal(1, changes, "drawn only when something changes");
        size = 32;
        tray.Show(42, false);
        Check.True(changes == 2 && shown!.Width == 32, "or when the taskbar has another scale");
        tray.Show(null, true); tray.Show(null, false);
        Check.True(changes == 3 && tray.Shown == (null, false, 32), "the standard icon knows no charging");
        tray.Dispose(); tray.Dispose(); tray.Show(5, false);
        Check.True(shown == null && changes == 4 && tray.Shown == null, "gone, and nothing afterwards");
    }

    [Test] static Task TheNumberFollowsTheHeadset() => WindowTests.Run("{}", _ => { }, async r =>
    {
        var w = r.Window;
        await r.Connected();
        Check.Equal((75, false), (w.TrayBattery.Percent!.Value, w.TrayBattery.Charging), "on without being asked for");
        r.Station!.Push(0xB7, 1, 8, 2);
        await Check.Eventually(() => w.TrayBattery == (12, true), "charging");
        r.Station.Push(0xB7, 8, 8, 8);
        await Check.Eventually(() => w.TrayBattery == (100, false), "full");
        w.TrayBatteryCheck.IsChecked = false;
        Check.True(w.TrayBattery == (null, false) && !AppSettings.Load().TrayBattery, "switched off");
        w.TrayBatteryCheck.IsChecked = true;
        Check.True(w.TrayBattery.Percent == 100 && AppSettings.Load().TrayBattery, "and on");
        r.Station.HeadsetOn = false;
        r.Station.Push(0xB7, 8, 8, 1);
        await Check.Eventually(() => w.TrayBattery == (null, false), "the standard icon while it is off");
        r.Station.HeadsetOn = true;
        await w.RefreshStateAsync();
        await Check.Eventually(() => w.TrayBattery.Percent != null, "back");
        var s = r.Station;
        r.Station = null;
        s.Unplug();
        await Check.Eventually(() => w.TrayBattery == (null, false) && w.ConnText.Text == "Base station not found", "and without the base station");
    });

    [Test] static async Task OtherHeadsetsShowWhatTheyKnow()
    {
        foreach (var (name, percent, charging) in new (string, int?, bool)[] { ("nova5", 47, false), ("nova5x", 66, true), ("nova7", 75, false), ("elite", 55, false), ("nova7white", null, false), ("prowired", null, false) })
            await WindowTests.Run("{}", r => { r.Station = null; r.Bus = new Device.Models.SimulatedBus(Device.Models.SimulatedHeadset.Demo(name)); }, async r =>
            {
                await r.Connected();
                await Check.Eventually(() => r.Window.TrayBattery == (percent, charging), $"{name}: {r.Window.TrayBattery}");
                Check.Equal(percent != null, r.Window.TrayBatteryCheck.Visibility == System.Windows.Visibility.Visible, name + ": offered only where there is a level");
            });
    }

    /// <summary>The whole way with Windows' real tray, for a moment.</summary>
    [Test] static Task TheRealTrayIconIsMadeAndRemoved() => Ui.Run(async () =>
    {
        System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
        var w = new MainWindow(new AppServices { OpenStation = () => new Device.SimulatedStation().Open(), Audio = new Audio.SimulatedAudio(), ShowTray = true, StartTime = TimeSpan.Zero });
        Ui.ShowOffScreen(w);
        await Check.Eventually(() => w.TrayIconShown is { Percent: 75, Charging: false }, "the number is in the tray");
        w.ForceClose();
        Check.True(w.TrayIconShown == null, "and gone with the window");
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SendMessageW(IntPtr window, uint message, nint w, nint l);

    /// <summary>
    /// Windows tells of another scale in one of these ways, with or without another resolution. Not with a Nova Pro Wireless: its volume
    /// is asked for four times a second, which redraws the icon as well and hides whether the message did.
    /// </summary>
    [Test] static Task AnotherScaleRedrawsTheTrayIcon() => Ui.Run(async () =>
    {
        System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
        int size = 16;
        var bus = new Device.Models.SimulatedBus(Device.Models.SimulatedHeadset.Demo("nova5"));
        var w = new MainWindow(new AppServices { OpenStation = () => null, Headsets = bus, Audio = new Audio.SimulatedAudio(), ShowTray = true, StartTime = TimeSpan.Zero, TraySize = () => size });
        Ui.ShowOffScreen(w);
        try
        {
            await Check.Eventually(() => w.TrayIconShown == (47, false, 16), "drawn at 100%");
            await Ui.Idle(1000); // everything at the start is over
            var window = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            var place = System.Runtime.InteropServices.Marshal.AllocHGlobal(16); // where the window should go: where it is
            try
            {
                int[] rect = [-6000, -6000, -6000 + (int)w.ActualWidth, -6000 + (int)w.ActualHeight];
                System.Runtime.InteropServices.Marshal.Copy(rect, 0, place, 4);
                foreach (var (message, name, wide, l) in new (uint, string, nint, nint)[] { (0x02E0, "WM_DPICHANGED", 96 << 16 | 96, place), (0x001A, "WM_SETTINGCHANGE", 0, 0), (0x007E, "WM_DISPLAYCHANGE", 32, 0) })
                {
                    size += 4;
                    SendMessageW(window, message, wide, l);
                    // Well before the battery is asked for again, which would hide that nothing happened.
                    await Check.Eventually(() => w.TrayIconShown?.Size == size, $"{name}: {w.TrayIconShown} instead of {size}", 800);
                }
                // The taskbar can be later than the message.
                SendMessageW(window, 0x001A, 0, 0);
                await Ui.Idle(200);
                size += 4;
                await Check.Eventually(() => w.TrayIconShown?.Size == size, "looked at once more", 3000);
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(place); }
        }
        finally { w.ForceClose(); }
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

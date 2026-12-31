using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BaseDeck.Presets;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The main window on small screens, with messages, with long names, and used with the keyboard.</summary>
internal static class LayoutTests
{
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);
    private struct RECT { public int L, T, R, B; }

    private const string LongName = "SteelSeries Arctis Nova Pro Wireless ParametricEQ";
    private const string AutoEq = "Preamp: -6.4 dB\nFilter 1: ON LSC Fc 105 Hz Gain -3.4 dB Q 0.70\nFilter 2: ON PK Fc 190 Hz Gain -5.1 dB Q 0.90\nFilter 3: ON PK Fc 4100 Hz Gain 6.2 dB Q 3.10\nFilter 4: ON HSC Fc 10000 Hz Gain -2.0 dB Q 0.70";
    private const string Games = """{"Games":[{"Name":"Alpha","Path":"D:\\A\\a.exe"},{"Name":"Beta","Path":"D:\\B\\b.exe"},{"Name":"Gamma","Path":"D:\\C\\c.exe"}]}""";

    /// <summary>What Windows leaves free: 1366 x 768 at 125 %, 1920 x 1080 at 150 % and at 200 %.</summary>
    private static readonly Size[] Screens = [new(1093, 582), new(1280, 688), new(960, 492)];

    private static Rect Place(FrameworkElement e, Visual within) => e.TransformToAncestor(within).TransformBounds(new Rect(e.RenderSize));
    private static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent));
    private static async Task SetSize(MainWindow w, double width, double height) { (w.Width, w.Height) = (width, height); await Ui.Idle(150); }
    private static IEnumerable<string> Buttons(MainWindow w) => AccessTests.All<Button>(w.Notices).Select(b => (string)b.Content);

    // ---- Size ---------------------------------------------------------------------------------------

    [Test] static Task TheWindowOpensWithinTheScreen() => Ui.Run(() =>
    {
        // Windows places it on the screen that is really there, so only sizes that this one has room for tell something.
        var here = SystemParameters.WorkArea.Size;
        foreach (var screen in Screens.Where(s => s.Width <= here.Width && s.Height <= here.Height).Prepend(here))
        {
            var w = new MainWindow(new AppServices { OpenStation = () => null, Audio = new Audio.SimulatedAudio(), ShowTray = false, Screen = screen });
            var handle = new WindowInteropHelper(w).EnsureHandle(); // made, never shown
            GetWindowRect(handle, out var r);
            var real = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            string at = $"for {screen}: {r.L},{r.T} to {r.R},{r.B} on {real}, {w.Width} x {w.Height}, at least {w.MinWidth} x {w.MinHeight}";
            w.ForceClose();
            Check.True(r.T >= real.Top && r.L >= real.Left, "the title bar is on the screen " + at);
            // In the middle only when it had its final size before Windows placed it.
            Check.True(Math.Abs(r.T + r.B - real.Top - real.Bottom) <= 4 && Math.Abs(r.L + r.R - real.Left - real.Right) <= 4, "in the middle " + at);
            Check.True(w.Width < screen.Width && w.Height < screen.Height && w.MinHeight <= w.Height && w.MinWidth <= w.Width, "it fits " + at);
        }
        return Task.CompletedTask;
    });

    [Test] static Task TheSmallestSizeFitsTheScreenTheWindowIsMovedTo() => Ui.Run(async () =>
    {
        Size usual = new(880, 540), large = new(1920, 1032);
        Check.Equal(usual, MainWindow.SmallestOn(large, usual), "there is room");
        Check.Equal(new Size(880, 476), MainWindow.SmallestOn(Screens[2], usual), "1920 x 1080 at 200 %");
        Check.Equal(new Size(624, 384), MainWindow.SmallestOn(new(640, 400), usual), "even less");

        Size? screen = large;
        var w = new MainWindow(new AppServices { OpenStation = () => null, Audio = new Audio.SimulatedAudio(), ShowTray = false, ScreenOf = _ => screen, Screen = large });
        Ui.ShowOffScreen(w);
        async Task MoveTo(Size to) { screen = to; w.Left += to == large ? -40 : 40; await Ui.Idle(100); }
        await SetSize(w, 880, 400);
        Check.Equal(540.0, w.ActualHeight, "on a large screen");
        await MoveTo(Screens[2]);
        Check.Equal(540.0, w.ActualHeight, "moving it doesn't change its size");
        await SetSize(w, 880, 400);
        Check.Equal(476.0, w.ActualHeight, "but it can be made to fit");
        await MoveTo(large);
        Check.Equal(540.0, w.ActualHeight, "and back again");
        w.ForceClose();
    });

    [Test] static Task MessagesLeaveTheHeadsetPageUsable() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.KeepWithin(Screens[2]);
        await w.ImportAsync(ShareText.Read(AutoEq)!); // the longest text above the curve
        async Task Look(string what)
        {
            await Ui.Idle(150);
            string at = $" ({what}, {w.ActualWidth:0} x {w.ActualHeight:0})";
            Check.True(w.Graph.ActualHeight >= 80, $"the curve can be seen, {w.Graph.ActualHeight:0} high" + at);
            Check.True(w.NoticeScroll.ActualHeight <= w.ActualHeight / 3 + 1, "messages take a third at most" + at);
            foreach (FrameworkElement e in new FrameworkElement[] { w.UndoBtn, w.ShareBtn, w.DeleteBtn, w.ApplyStatus, w.BlindBtn })
            {
                Check.True(Place(e, w.PageHeadset).Bottom <= w.PageHeadset.ActualHeight, $"{e.Name} isn't cut off" + at);
                e.BringIntoView();
                await Ui.Idle();
                var seen = Place(e, w.HeadsetScroll);
                Check.True(seen.Top >= -1 && seen.Bottom <= w.HeadsetScroll.ActualHeight + 1, $"{e.Name} can be scrolled to" + at);
            }
            Check.True(w.PresetList.ActualHeight >= 60, $"presets can be seen, {w.PresetList.ActualHeight:0}" + at);
        }
        foreach (var (width, height) in new[] { (880.0, 540.0), (944, 476), (1077, 566), (1180, 760) })
        {
            await SetSize(w, width, height);
            await Look("no messages");
            double top = Place(w.HeadsetScroll, w).Top;
            if (height >= 540) Check.Equal(Visibility.Collapsed, w.HeadsetScroll.ComputedVerticalScrollBarVisibility, "scroll bar without messages");
            for (int i = 0; i < 5; i++) w.Notices.Show("test" + i, NoticeKind.Warning, $"Message {i}: another program is using the microphone or the cable alone. Close it, and it starts by itself. This is long enough for two lines.", ("OK", () => { }));
            await Look("five messages");
            Check.True(Place((FrameworkElement)w.Notices.Children[^1], w.NoticeScroll).Bottom <= w.NoticeScroll.ActualHeight + 11, "the newest message is in sight");
            for (int i = 0; i < 5; i++) w.Notices.Remove("test" + i);
            await Ui.Idle();
            Check.Equal(top, Place(w.HeadsetScroll, w).Top, "no gap is left behind");
        }
        File.Delete(w.PresetList.Items.OfType<EqPreset>().First(p => p.Source == PresetSource.Mine).FilePath!);
    });

    [Test] static Task TheThreeCardsFitInTheSmallestWindow() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        await SetSize(w, w.MinWidth, w.MinHeight);
        void Look(string what)
        {
            double over = w.PageHeadset.ColumnDefinitions.Sum(c => c.ActualWidth) + w.PageHeadset.Margin.Right - w.HeadsetScroll.ViewportWidth;
            Check.True(over < 0.5, $"{over:0.#} too wide {what}");
        }
        Look("alone");
        w.Notices.Show("test", NoticeKind.Info, "One message.\nWith two lines.", ("OK", () => { }));
        await Ui.Idle(150);
        Check.Equal(Visibility.Visible, w.HeadsetScroll.ComputedVerticalScrollBarVisibility, "scroll bar");
        Look("with a message and the scroll bar");
    });

    [Test] static Task TypedTextStartsWhereTheHintWas() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        double hint = Place(w.SearchHint, w).Left;
        w.Search.Text = "bass";
        await Ui.Idle(150);
        Check.Near(hint, w.Search.TransformToAncestor(w).Transform(w.Search.GetRectFromCharacterIndex(0).TopLeft).X, 1, "start of the text");
    });

    [Test] static Task NoPageIsPulledApartInAWideWindow() => WindowTests.Run(Games, _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        await SetSize(w, 1500, 760);
        foreach (var tab in AccessTests.Tabs(w).Where(t => t != w.TabHeadset))
        {
            w.ShowPage(tab);
            await Ui.Idle(150);
            var widest = AccessTests.All<Border>(w).Where(b => b.IsVisible && b.Style == w.FindResource("Card")).Max(b => b.ActualWidth);
            // WPF rounds to whole pixels of the screen: at 175 % the limit of 1130 becomes 1130.29.
            Check.True(widest < 1130 + 1 / System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX, $"{tab.Content} has a card {widest:0} wide in a window {w.ActualWidth:0} wide");
        }
    });

    [Test] static Task OwnPresetsDoNotMakeTheCurveJump() => WindowTests.Run("{}", _ => PresetLibrary.SaveMine("Evening", [3, 2, 1, 0, 0, 0, 0, 1, 0, 0]), async r =>
    {
        await r.Connected();
        var w = r.Window;
        await SetSize(w, 1180, 760);
        async Task<double> With(string name) { w.PresetList.SelectedItem = w.PresetList.Items.OfType<EqPreset>().First(p => p.Name == name); await Ui.Idle(700); return w.Graph.ActualHeight; }
        double built = await With("Warm"), mine = await With("Evening");
        Check.True(w.DeleteBtn.IsVisible, "it can be deleted");
        Check.Equal(built, mine, "height of the curve");
        File.Delete(((EqPreset)w.PresetList.SelectedItem).FilePath!);
    });

    [Test] static Task TheWheelScrollsThePageWhenAListIsAtItsEnd() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.KeepWithin(Screens[2]);
        await SetSize(w, 944, 476);
        w.Notices.Show("test", NoticeKind.Info, "Two\nlines");
        await Ui.Idle(150);
        var list = AccessTests.All<ScrollViewer>(w.PresetList).First();
        async Task Wheel(int delta)
        {
            var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            var over = AccessTests.All<ListBoxItem>(w.PresetList).First();
            over.RaiseEvent(e);
            if (!e.Handled) over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
            await Ui.Idle();
        }
        await Wheel(-120);
        Check.True(list.VerticalOffset > 0 && w.HeadsetScroll.VerticalOffset == 0, "first the list itself");
        list.ScrollToEnd();
        await Ui.Idle();
        await Wheel(-120);
        Check.True(w.HeadsetScroll.VerticalOffset > 0, "then the page");
        list.ScrollToTop();
        await Ui.Idle();
        await Wheel(120);
        Check.Equal(0.0, w.HeadsetScroll.VerticalOffset, "and back up");
    });

    // ---- Long names ---------------------------------------------------------------------------------

    [Test] static Task LongPresetNamesStayInTheirPlace() => WindowTests.Run(Games, _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        await w.ImportAsync(ShareText.Read(AutoEq)!, LongName);
        foreach (var width in new[] { 1180.0, 880 })
        {
            await SetSize(w, width, 640);
            Check.True(w.Legend.IsVisible && Place(w.PresetTitle, w).Right <= Place(w.Legend, w).Left, $"the name ends before the legend at {width}");
        }
        Check.True(w.PresetTitle.TextTrimming == TextTrimming.CharacterEllipsis && (string)w.PresetTitle.ToolTip == LongName, "the whole name in the tooltip");
        Check.True(AccessTests.All<TextBlock>(w.PresetList).Any(t => t.Text == LongName && (string)t.ToolTip == LongName), "also in the list");

        w.ShowPage(w.TabGames);
        var eq = w.PageGames.EqBox(w.Games[0]);
        eq.SelectedItem = eq.Items.Cast<object>().First(c => c.ToString() == LongName);
        await Ui.Idle(200);
        Check.True(AccessTests.All<TextBlock>(eq).Any(t => t.Text == LongName && t.TextTrimming == TextTrimming.CharacterEllipsis), "shortened with an ellipsis in a closed list");
        Check.Equal(LongName, (string)eq.ToolTip, "tooltip of the list");
        File.Delete(w.PresetList.Items.OfType<EqPreset>().First(p => p.Name == LongName).FilePath!);
    });

    [Test] static Task ALongNameLeavesRoomForAllButtonsOfTheBlindTest() => Ui.Run(async () =>
    {
        var b = await BlindResult();
        double left = Place(b.AgainBtn, (Visual)b.Content).Left;
        string name = System.Windows.Automation.AutomationProperties.GetName(b.UseBtn);
        b.Close();
        Check.True(left >= 0, $"\"Compare again\" starts at {left:0}");
        Check.True(name.Contains(LongName), "a screen reader still says which one: " + name);
    });

    private static async Task<BlindWindow> BlindResult()
    {
        BlindChoice[] c = [new(LongName, [1, 1, 1, 1, 1, 0, 0, 0, 0, 0], "b"), new("No EQ", new double[10], null)];
        var b = new BlindWindow(c, 0, 1, _ => Task.FromResult(true), () => new Sound.SilentPlayer(), TimeSpan.FromMilliseconds(5));
        Ui.ShowOffScreen(b);
        await b.StartAsync();
        while (b.Test is { Done: false } t) { await b.HearAsync(1); await b.HearAsync(2); b.Answer(t.Behind(1) == 0 ? 1 : 2); }
        await Ui.Idle(200);
        return b;
    }

    // ---- What is said -------------------------------------------------------------------------------

    private static void GgMix(WindowTests.Rig r) => r.Gg = r.Station!.SonarMode = r.Station.ChatMix = true;

    [Test] static Task GgHasOneMessageAndItAsksAboutTheDial() => WindowTests.Run("{}", GgMix, async r =>
    {
        await r.Connected();
        var w = r.Window;
        await Check.Eventually(() => Buttons(w).Contains("Leave it"), "asked");
        Check.True(w.Notices.Children.Count == 1 && w.Notices.TextOf("gg")!.Contains("dial") && w.Notices.TextOf("gg")!.Contains("Quit") && w.Notices.TextOf("gg")!.Contains("Sonar's microphone"), "one message with both");
        await w.PollBatteryAsync();
        Check.Equal("Make it a volume dial,Leave it", string.Join(",", Buttons(w)), "still the same after looking for GG again");
        WindowTests.Press(w, "Leave it");
        await w.PollBatteryAsync();
        Check.Equal(0, w.Notices.Children.Count, "messages after the answer");
        Check.True(AppSettings.Load().Dial == "chatmix" && r.Station!.ChatMix, "remembered, nothing sent");
    });

    [Test] static Task TheDialChosenOnThePageLeavesOnlyTheWarning() => WindowTests.Run("{}", GgMix, async r =>
    {
        await r.Connected();
        var w = r.Window;
        await Check.Eventually(() => Buttons(w).Contains("Leave it"), "asked");
        w.DialVolume.IsChecked = true;
        await Check.Eventually(() => !r.Station!.ChatMix && !r.Station.SonarMode, "volume dial");
        Check.Equal("OK", string.Join(",", Buttons(w)), "only the warning is left");
        Check.True(w.Notices.TextOf("gg")!.Contains("Sonar's microphone"), "Discord would stay silent without GG");
        // GG quits and leaves the dial mixing: known by now, so it is put right without a question.
        r.Station!.SonarMode = r.Station.ChatMix = true;
        r.Gg = false;
        await w.PollBatteryAsync();
        await Check.Eventually(() => !r.Station.ChatMix && w.Notices.Children.Count == 0, "settled when GG has quit");
    });

    [Test] static Task WhoeverHasTheMixOnTheDialIsNotAskedAboutGgsDial() => WindowTests.Run("""{"MixDial":true}""", GgMix, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Notices.IsShown("gg"), "warned about GG");
        await Ui.Idle(500);
        Check.Equal("OK", string.Join(",", Buttons(r.Window)), "no question that was answered long ago");
        Check.True(r.Window.DialMix.IsChecked == true && AppSettings.Load().MixDial, "the dial is shown as it is, and the choice kept");
    });

    [Test] static Task AnotherOutputIsMentionedWhereItMatters() => WindowTests.Run(null, r => r.Audio.SetDefault("speakers"), async r =>
    {
        await r.Connected();
        var (w, welcome) = (r.Window, r.Window.Welcome!);
        await Check.Eventually(() => welcome.SoundHint.Text.Contains("another device") && welcome.SoundHint.Text.Contains("volume keys") && welcome.OutputBtn.IsVisible, "said on the first launch");
        welcome.KeysCheck.IsChecked = false;
        Click(welcome.KeysCheck);
        Check.True(welcome.SoundHint.Text.Contains("another device") && !welcome.SoundHint.Text.Contains("volume keys"), "nothing about the keys without that option: " + welcome.SoundHint.Text);
        w.EndWelcome();
        await Ui.Idle();
        Check.True(w.OutputNote.IsVisible && w.OutputText.Text.Contains("another device"), "said under the volume");
        r.Audio.SetDefault("sim-out");
        await Check.Eventually(() => !w.OutputNote.IsVisible, "gone with the headset as the output");
        r.Audio.SetDefault("speakers");
        await Check.Eventually(() => w.OutputNote.IsVisible, "and back");
        r.Station!.HeadsetOn = false;
        r.Station.Push(0xB7, 6, 8, 1);
        await Check.Eventually(() => !w.OutputNote.IsVisible, "quiet while the headset is off");
    });

    [Test] static Task TheWelcomeStaysTrueAfterASoundWasChosen() => WindowTests.Run(null, _ => { }, async r =>
    {
        await r.Connected();
        Check.True(r.Window.Welcome!.SoundHint.Text.Contains("click a preset to hear it right away") && !r.Window.Welcome.OutputBtn.IsVisible, "the headset is the output");
        await r.Window.PlayFromWelcomeAsync("Footsteps");
        await Check.Eventually(() => r.Station!.Eq[0] == 8, "Footsteps is on the headset");
        Check.True(!r.Window.Welcome.StateText.Text.Contains("Nothing on it has been changed") && r.Window.Welcome.StateText.Text.Contains("Original settings"), r.Window.Welcome.StateText.Text);
    });

    [Test] static Task TheWelcomeOffersToSpareTheScreen() => WindowTests.Run(null, _ => { }, async r =>
    {
        var (w, welcome) = (r.Window, r.Window.Welcome!);
        await r.Connected();
        await Check.Eventually(() => welcome.ScreenPart.IsVisible, "offered with a base station that has a screen");
        Check.True(welcome.ScreenCheck.IsChecked == false && AppSettings.Load().ScreenOffMinutes == 0, "but not chosen for anybody");
        Check.True(welcome.ScreenHint.Text.Contains("burn in") && welcome.ScreenHint.Text.Contains("10 minutes"), welcome.ScreenHint.Text);
        r.PcIdle = TimeSpan.FromMinutes(11); // nobody has been there for longer than that
        await Task.Delay(300);
        Check.True(!r.Station!.Dark, "lit as long as nobody chose this");
        welcome.ScreenCheck.IsChecked = true;
        Click(welcome.ScreenCheck);
        Check.True(AppSettings.Load().ScreenOffMinutes == 10 && w.BaseStation.Away.SelectedIndex == 2, "one click, also shown in Settings");
        await Check.Eventually(() => r.Station.Dark, "and the screen really goes dark");
        welcome.ScreenCheck.IsChecked = false;
        Click(welcome.ScreenCheck);
        Check.True(AppSettings.Load().ScreenOffMinutes == 0 && w.BaseStation.Away.SelectedIndex == 0, "and undone with another");
        await Check.Eventually(() => r.Station.Picture == null, "the base station shows its own screen again");
        r.PcIdle = TimeSpan.Zero;
        welcome.ScreenCheck.IsChecked = true;
        Click(welcome.ScreenCheck);
        w.EndWelcome();
        Check.Equal(10, AppSettings.Load().ScreenOffMinutes, "kept after the welcome");
    });

    [Test] static Task TheWelcomeOffersNoScreenThatIsNotThere() => WindowTests.Run(null, r => r.Station = null, async r =>
    {
        var welcome = r.Window.Welcome!;
        await Check.Eventually(() => r.Window.ConnText.Text == "Base station not found", "nothing connected");
        Check.True(welcome.ScreenPart.Visibility == Visibility.Collapsed, "no base station");
        r.Station = new Device.SimulatedStation();
        await Check.Eventually(() => welcome.ScreenPart.IsVisible, "offered as soon as there is one", 8000);
        var s = r.Station;
        r.Station = null;
        s.Unplug();
        await Check.Eventually(() => welcome.ScreenPart.Visibility == Visibility.Collapsed, "and gone with it");
    });

    [Test] static async Task TheWelcomeOffersNoScreenThatCannotBeTurnedOff()
    {
        static void Hidden(WindowTests.Rig r, string why) => Check.True(r.Window.Welcome!.ScreenPart.Visibility == Visibility.Collapsed && AppSettings.Load().ScreenOffMinutes == 0, why);
        await WindowTests.Run(null, r => r.Station!.Corrupt = (op, x) => { if (op == 0xB0) x[6] = 0x77; return x; }, async r =>
        {
            await Check.Eventually(() => r.Window.Welcome!.StateTitle.Text == "Connected (read-only)", "read-only", 9000);
            await Ui.Idle(200);
            Hidden(r, "a base station that is only read");
            System.IO.File.Delete(ErrorLog.FilePath); // the odd answer was written down, as it should be
        });
        await WindowTests.Run(null, r => r.Station = new Device.SimulatedStation(featureLength: 0), async r =>
        {
            await r.Connected();
            await Check.Eventually(() => r.Window.Welcome!.Sounds.IsEnabled, "ready");
            Hidden(r, "one without a screen that takes pictures");
        });
        foreach (var demo in new[] { "elite", "nova5" })
            await WindowTests.Run(null, r => { r.Station = null; r.Bus = new Device.Models.SimulatedBus(Device.Models.SimulatedHeadset.Demo(demo)); }, async r =>
            {
                await Check.Eventually(() => r.Window.Welcome!.StateTitle.Text.EndsWith(": connected"), "connected", 8000);
                Hidden(r, demo + ": BaseDeck knows no way to turn its screen off, if it has one");
            });
    }

    [Test] static void TheTrayMessageFits() => Check.True(MainWindow.TrayHint.Length <= 255, "Windows cuts off longer ones");

    [Test] static Task TheSameThingHasTheSameName() => WindowTests.Run(null, r => r.Station!.HeadsetOn = false, async r =>
    {
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is off", "off");
        Check.Equal(((TextBlock)r.Window.StartupCheck.Content).Text, ((TextBlock)r.Window.Welcome!.StartCheck.Content).Text, "start with Windows");
        Check.True(AccessTests.All<TextBlock>(r.Window.BatteryPanel).Any(t => t.Text.StartsWith("Base station ")) || !r.Window.Header.IsVisible, "base station");
        var f = new TrayFlyout();
        Ui.ShowOffScreen(f);
        f.Update(new FlyoutState { Station = true, HeadsetOn = false });
        await Ui.Idle();
        string status = f.StatusText.Text;
        f.ForceClose();
        Check.Equal(r.Window.ConnText.Text, status, "headset off");
    });

    // ---- Keyboard -----------------------------------------------------------------------------------

    /// <summary>A key with Ctrl held, in this thread's own table of pressed keys only. Keys really pressed meanwhile
    /// are merged into that table when it is next read, so it is read once and, if need be, set again.</summary>
    private static void Ctrl(Window w, Key key)
    {
        var keys = new byte[256];
        keys[0x11] = keys[0xA2] = 0x80;
        try
        {
            for (int i = 0; i < 20 && Keyboard.Modifiers != ModifierKeys.Control; i++) SetKeyboardState(keys);
            Check.Equal(ModifierKeys.Control, Keyboard.Modifiers, "Ctrl is held");
            w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        }
        finally { SetKeyboardState(new byte[256]); }
    }

    [Test] static Task EqShortcutsOnlyWorkWhereTheEqIs() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.SetBand(4, 6);
        foreach (var tab in new[] { w.TabMix, w.TabGames, w.TabMic, w.TabSettings })
        {
            w.ShowPage(tab);
            await Ui.Idle();
            Ctrl(w, Key.Z);
            Check.Equal(6.0, w.EqValue(4), $"the EQ after Ctrl+Z on {tab.Content}");
        }
        w.ShowPage(w.TabHeadset);
        await Ui.Idle();
        Ctrl(w, Key.Z);
        Check.True(w.EqValue(4) != 6, $"undone on its own page (focus on {Keyboard.FocusedElement}, undo {w.UndoBtn.IsEnabled})");
    });

    [Test] static Task EqShortcutsDoNothingBehindTheWelcome() => WindowTests.Run(null, _ => { }, async r =>
    {
        await r.Connected();
        await r.Window.PlayFromWelcomeAsync("Footsteps");
        await Check.Eventually(() => r.Station!.Eq[0] == 8, "Footsteps plays");
        double chosen = r.Window.EqValue(0);
        Ctrl(r.Window, Key.Z);
        Check.Equal(chosen, r.Window.EqValue(0), "the EQ");
    });

    [Test] static Task TheKeyboardKeepsItsPlace() => WindowTests.Run(Games, _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.ShowPage(w.TabGames);
        await Ui.Idle(200);
        async Task Remove(string game)
        {
            var b = AccessTests.All<Button>(w.PageGames).First(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Remove " + game);
            b.Focus();
            Click(b);
            await Ui.Idle(100);
        }
        string At() => Keyboard.FocusedElement is FrameworkElement e ? System.Windows.Automation.AutomationProperties.GetName(e) is { Length: > 0 } n ? n : e.Name : "nothing";

        await Remove("Beta");
        Check.Equal("EQ for Gamma", At(), "after removing one in the middle");
        var undo = AccessTests.All<Button>(w.Notices).First(b => (string)b.Content == "Undo");
        undo.Focus();
        Click(undo);
        await Ui.Idle(100);
        Check.Equal("EQ for Beta", At(), "after bringing it back");
        await Remove("Gamma");
        Check.Equal("EQ for Beta", At(), "after removing the last in the list");
        await Remove("Beta");
        await Remove("Alpha");
        Check.Equal("PickBtn", At(), "after removing all");

        w.Notices.Show("a", NoticeKind.Info, "One", ("OK", () => w.Notices.Remove("a")));
        w.Notices.Show("b", NoticeKind.Info, "Two", ("OK", () => w.Notices.Remove("b")));
        w.Notices.Remove("games");
        Check.Equal("PickBtn", At(), "a message that goes by itself takes nothing away");
        await Ui.Idle();
        AccessTests.All<Button>(w.Notices).First().Focus();
        w.Notices.Show("a", NoticeKind.Info, "One, changed", ("Fine", () => w.Notices.Remove("a")));
        Check.True(Keyboard.FocusedElement is Button { Content: "Fine" }, "the new text of the same message");
        Click((Button)Keyboard.FocusedElement);
        Check.True(Keyboard.FocusedElement is Button { Content: "OK" } next && next.IsDescendantOf(w.Notices), "the next message");
        Click((Button)Keyboard.FocusedElement);
        Check.True(Keyboard.FocusedElement == w.TabGames, "the page's tab after the last one, not " + At());
    });

    [Test] static Task ButtonsThatSwitchThemselvesOffPassTheKeyboardOn() => WindowTests.Run("{}", r => r.Mix = Audio.SimulatedMix.WithPrograms, async r =>
    {
        await r.Connected();
        var w = r.Window;
        async Task Press(Button b, Control next)
        {
            await Check.Eventually(() => b.IsEnabled, b.Name + " can be pressed");
            b.Focus();
            Click(b);
            await Check.Eventually(() => !b.IsEnabled, b.Name + " is off");
            Check.True(Keyboard.FocusedElement == next, $"after {b.Name} the keyboard is on {(Keyboard.FocusedElement as FrameworkElement)?.Name ?? "nothing"}");
        }
        w.SetBand(3, 4);
        await Press(w.UndoBtn, w.RedoBtn);
        await Press(w.RedoBtn, w.UndoBtn);
        w.ShowPage(w.TabMix);
        await Ui.Idle(200);
        w.MoveMix(50);
        await Press(w.PageMix.PutBackBtn, w.PageMix.Mix);
        w.ShowPage(w.TabMic);
        w.PageMic.OnMore(w, new());
        await Ui.Idle(200);
        var band = AccessTests.All<Slider>(w.PageMic.BandHost).First();
        band.Value = 4;
        await Press(w.PageMic.FlatBtn, band);
    });

    // ---- Pictures -----------------------------------------------------------------------------------

    internal static async Task Shots(string folder, string? filter)
    {
        async Task Shot(string name, Size size, Func<WindowTests.Rig, Task>? then = null, Action<WindowTests.Rig>? before = null, string? settings = Games, Theme.ContrastColors? theme = null, bool pages = false)
        {
            name = "layout-" + name;
            if (filter != null && !name.Contains(filter)) return;
            Theme.Force(theme);
            AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
            var r = new WindowTests.Rig { Mix = Audio.SimulatedMix.WithPrograms };
            before?.Invoke(r);
            await r.Start(settings);
            r.Window.KeepWithin(new(size.Width + 16, size.Height + 16));
            await SetSize(r.Window, size.Width, size.Height);
            await Ui.Idle(1500);
            if (then != null) await then(r);
            await Ui.Idle(400);
            foreach (var tab in pages ? AccessTests.Tabs(r.Window) : [r.Window.TabHeadset])
            {
                if (pages) { r.Window.ShowPage(tab); await Ui.Idle(400); }
                Ui.Save(r.Window, Path.Combine(folder, name + (pages ? "-" + ((string)tab.Content).ToLowerInvariant() : "") + ".png"));
            }
            r.Window.ForceClose();
            Theme.Force(null);
        }
        Size normal = new(1180, 760), small = new(880, 540), tiny = new(944, 476);
        foreach (var (name, s) in new[] { ("laptop125", new Size(1077, 566)), ("laptop150", new Size(1264, 672)), ("laptop200", tiny) })
        {
            await Shot(name, s, pages: true);
            await Shot(name + "-messages", s, Messages, pages: true);
            await Shot(name + "-welcome", s, settings: null, before: r => r.Audio.SetDefault("speakers"));
        }
        await Shot("messages", normal, Messages);
        await Shot("messages-small", small, Messages);
        await Shot("messages-contrast", small, Messages, theme: Tests.Shots.NightSky);
        await Shot("gg", normal, before: GgMix);
        await Shot("gg-small", small, before: GgMix);
        await Shot("output", normal, before: r => r.Audio.SetDefault("speakers"));
        await Shot("output-small", small, before: r => r.Audio.SetDefault("speakers"));
        await Shot("output-contrast", normal, before: r => r.Audio.SetDefault("speakers"), theme: Tests.Shots.Desert);
        await Shot("output-welcome", normal, before: r => r.Audio.SetDefault("speakers"), settings: null);
        await Shot("nothing-small", small, before: r => r.Station = null);
        await Shot("nothing-tiny", tiny, before: r => r.Station = null);
        foreach (var (name, s, theme) in new (string, Size, Theme.ContrastColors?)[] { ("name", normal, null), ("name-small", small, null), ("name-contrast", normal, Tests.Shots.NightSky) })
            await Shot(name, s, async r => { await r.Window.ImportAsync(ShareText.Read(AutoEq)!, LongName); r.Window.PageGames.EqBox(r.Window.Games[0]).SelectedIndex = 2; }, theme: theme, pages: name != "name-contrast");
        if (filter == null || "layout-blind".Contains(filter))
        {
            var b = await BlindResult();
            Ui.Save(b, Path.Combine(folder, "layout-blind.png"));
            b.Close();
            var f = new TrayFlyout();
            Ui.ShowOffScreen(f);
            f.Update(new FlyoutState { Station = true, HeadsetOn = true, Battery = 75, Spare = 100, Volume = 54, VolumeAvailable = true, MicVolume = 70, Sidetone = 2, EqName = "Playing: " + LongName });
            await Ui.Idle(200);
            Ui.Save(f, Path.Combine(folder, "layout-flyout.png"));
            f.ForceClose();
        }

        static Task Messages(WindowTests.Rig r)
        {
            var n = r.Window.Notices;
            n.Show("made", NoticeKind.Info, "The EQ you made while playing Beta isn't on any more. Do you want to keep it for the next time?", ("Keep it for Beta", () => { }), ("No", () => { }));
            n.Show("voice", NoticeKind.Warning, "Your voice for other programs: Another program is using the microphone or the cable alone. Close it, and it starts by itself.", ("Show", () => { }), ("Switch it off", () => { }));
            n.Show("write", NoticeKind.Error, "The base station didn't take the last change. Try it once more; if that doesn't help, unplug its USB cable for a moment.");
            return Task.CompletedTask;
        }
    }
}

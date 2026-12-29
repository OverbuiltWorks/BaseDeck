using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BaseDeck.Device;
using BaseDeck.Device.Models;
using BaseDeck.Eq;
using BaseDeck.Games;
using BaseDeck.Install;
using BaseDeck.Presets;
using BaseDeck.SetupFile;
using BaseDeck.Sound;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Verifies all UX review P0, P1, and P2 fixes (uninstall safety, S0ix/async suspend, 2D scroll, High Contrast, OSD, copy).</summary>
internal static class UxReviewTests
{
    private static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent));

    // ---- P0 #1: Dark WPF UninstallDialog safe defaults ----------------------------------------

    [Test] static Task UninstallDialogDefaultsAreSafeAndOptIn() => Ui.Run(async () =>
    {
        using var rig = new InstallTests.Rig();
        var d = new UninstallDialog(rig.Places);
        Ui.ShowOffScreen(d);
        await Ui.Idle(100);
        try
        {
            Check.Equal(false, d.DeleteData, "data deletion unchecked by default");
            Check.Equal("Also delete my presets, settings, and headset backup", (string)d.DeleteDataCheck.Content);
            Check.True(d.CancelBtn.IsDefault && d.CancelBtn.IsCancel && !d.UninstallBtn.IsDefault, "Cancel/Esc is safe default, Uninstall is not default");
            Check.Equal("Uninstall", (string)d.UninstallBtn.Content);
            Check.Equal("Cancel", (string)d.CancelBtn.Content);
            Check.True(d.DataNote.Text.Contains(rig.Places.Data) && d.DataNote.Text.Contains("kept"), "explains data is kept by default");

            d.DeleteDataCheck.IsChecked = true;
            await Ui.Idle();
            Check.Equal(true, d.DeleteData, "opting in enables data deletion");
            Check.True(d.DataNote.Text.Contains("Permanently deletes") && d.DataNote.Text.Contains("cannot be undone"), "warns clearly when checked");
        }
        finally { d.Close(); }
    });

    [Test] static Task PreMainWindowPromptDoesNotShutdownApp() => Ui.Run(() =>
    {
        var app = Application.Current!;
        var prevMain = app.MainWindow;
        var prevMode = app.ShutdownMode;
        var prevShow = Prompt.Show;
        try
        {
            app.MainWindow = null;
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            Prompt.Show = d =>
            {
                d.WindowStartupLocation = WindowStartupLocation.Manual;
                d.Left = -6000;
                d.Top = -6000;
                d.ShowInTaskbar = false;
                d.ShowActivated = false;
                d.Loaded += (_, _) => d.Dispatcher.BeginInvoke(() =>
                {
                    if (d is MessageDialog m)
                    {
                        var peer = new ButtonAutomationPeer(m.Cancel ?? m.Ok);
                        ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                    }
                    else d.Close();
                });
                return d.ShowDialog();
            };

            Prompt.Info("Standalone startup notice", "BaseDeck");
            Check.True(!app.Dispatcher.HasShutdownStarted, "Prompt.Info before MainWindow did not trigger shutdown");
            Check.Equal(null, app.MainWindow, "Prompt.Info cleared auto-assigned MainWindow");
            Check.Equal(ShutdownMode.OnMainWindowClose, app.ShutdownMode, "ShutdownMode restored after Prompt.Info");

            bool confirmed = Prompt.AskConfirm("Use saved copy?", "BaseDeck", "Use saved copy", "Start fresh");
            Check.Equal(false, confirmed, "AskConfirm canceled cleanly via Cancel button");
            Check.True(!app.Dispatcher.HasShutdownStarted, "Prompt.AskConfirm before MainWindow did not trigger shutdown");
            Check.Equal(null, app.MainWindow, "Prompt.AskConfirm cleared auto-assigned MainWindow");
            Check.Equal(ShutdownMode.OnMainWindowClose, app.ShutdownMode, "ShutdownMode restored after Prompt.AskConfirm");
        }
        finally
        {
            Prompt.Show = prevShow;
            app.ShutdownMode = prevMode;
            app.MainWindow = prevMain;
        }
        return Task.CompletedTask;
    });

    // ---- P0 #2 + P1 #3: Async suspend budget (~1.2s), S0ix resume probe, hotplug, status ------

    [Test] static Task AsyncSuspendStaysWithinBudgetEvenWhenDeviceHangs() => WindowTests.Run("""{"MixDial":true,"ScreenOffMinutes":5}""", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        await MixTests.DialOurs(r);
        w.SetBand(0, 6); // pending EQ + save + mix dial + screen care
        s.HangWrites = true;

        var sw = Stopwatch.StartNew();
        await w.PauseAsync("The PC is going to sleep", MainWindow.PauseReason.Sleep);
        sw.Stop();

        Check.True(MainWindow.SleepTeardownBudgetMs <= 1200, "budget is <= 1.2 s");
        Check.True(sw.ElapsedMilliseconds < 2000, $"hung device teardown finished in {sw.ElapsedMilliseconds} ms (< 2000 ms Windows suspend cap)");
        Check.Equal("The PC is going to sleep", w.ConnText.Text);
        Check.True(w.HasSuspendResumeNotification, "Modern Standby S0ix notification registered");
        Check.True(w.HasDeviceNotification, "WM_DEVICECHANGE HID notification registered");

        s.HangWrites = false;
        // Resume immediately clears "The PC is going to sleep" before settleMs finishes.
        var resume = w.ResumeAsync(250, MainWindow.PauseReason.Sleep);
        Check.Equal("Reconnecting…", w.ConnText.Text, "sleep status cleared immediately on wake");
        await resume;
        await r.Connected();
    });

    [Test] static Task AsyncSleepDuringGameProfileRestoresSessionAndOffersByHandEq()
    {
        var browser = new RunningProgram(90, "browser.exe", @"C:\Programs\Browser\browser.exe");
        var progA = new RunningProgram(10, "a.exe", @"D:\A\a.exe");
        var progB = new RunningProgram(11, "b.exe", @"D:\B\b.exe");
        var programs = new SimulatedPrograms { Front = browser, Open = [browser] };
        var quick = new GameTimes(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(10));
        const string settings = """
            {"LastPresetKey":"BaseDeck|Warm","Games":[
              {"Name":"Alpha","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Footsteps","Noise":0},
              {"Name":"Beta","Path":"D:\\B\\b.exe","Preset":"BaseDeck|Deep bass"}
            ]}
            """;
        static byte[] Curve(string name) => BuiltInPresets.All.First(p => p.Name == name).Gains!.Select(HardwareEq.Encode).ToArray();
        static bool Plays(SimulatedStation s, string name) => s.EqSlot == 4 && s.Eq.SequenceEqual(Curve(name));

        return WindowTests.Run(settings, r =>
        {
            r.Programs = programs;
            r.GameTimes = quick;
        }, async r =>
        {
            await r.Connected();
            var (w, s) = (r.Window, r.Station!);
            var own = (byte[])s.Eq.Clone();

            // 1. By-hand EQ change during a game + async PauseAsync(Sleep): own EQ restored, before-game.json cleared, by-hand EQ offered.
            programs.Show(progB);
            await Check.Eventually(() => Plays(s, "Deep bass"), "Beta profile active");
            w.SetBand(4, 6);
            await Check.Eventually(() => s.Eq[4] == 32 && w.Notices.TextOf("game")?.StartsWith("You changed the sound") == true, "by-hand edit recorded");
            await w.PauseAsync("The PC is going to sleep", MainWindow.PauseReason.Sleep);
            Check.True(s.Eq.SequenceEqual(own), "own EQ restored on station during async sleep");
            Check.Equal(null, GameSession.Load(), "before-game.json cleared after async sleep restore");
            Check.True(AppSettings.Load().MadeInGame != null && w.Notices.IsShown("made"), "by-hand game EQ offered after async sleep");

            await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
            await Check.Eventually(() => Plays(s, "Deep bass"), "Beta profile back after wake", 9000);
            Check.True(w.Notices.IsShown("made"), "offer still visible after wake");
            WindowTests.Press(w, "No");
            programs.Close(progB, browser);
            await Check.Eventually(() => s.Eq.SequenceEqual(own), "own EQ back after Beta closes");

            // 2. Async PauseAsync(Sleep) during a blind test in a game updates EqBeforeBlindTest from game EQ to own EQ.
            programs.Show(progA);
            await Check.Eventually(() => Plays(s, "Footsteps") && s.Noise == 0, "Alpha profile active");
            await GameTests.Compare(w, async blind =>
            {
                blind.FirstBox.SelectedItem = blind.FirstBox.Items.Cast<BlindChoice>().First(c => c.Name == "Airy");
                await blind.StartAsync();
                await blind.HearAsync(1);
                await blind.HearAsync(2);
                programs.Close(progA, browser);
                await w.PauseAsync("The PC is going to sleep", MainWindow.PauseReason.Sleep);
                Check.True(s.Eq.SequenceEqual(own) && s.Noise == 2, "own EQ and noise restored during blind test async sleep");
                Check.Equal(null, GameSession.Load(), "game session cleared during blind test async sleep");
                var before = AppSettings.Load().EqBeforeBlindTest;
                Check.True(before?.Gains != null && before.Gains.Select(HardwareEq.Encode).SequenceEqual(own),
                    "EqBeforeBlindTest updated from game EQ to own EQ on async sleep");
            });

            await w.ResumeAsync(10, MainWindow.PauseReason.Sleep);
            await Check.Eventually(() => w.ConnText.Text == "Connected" && AppSettings.Load().EqBeforeBlindTest == null, "awake and blind test cleared", 9000);
            await Task.Delay(150);
            Check.True(s.Eq.SequenceEqual(own) && s.EqSlot == 4 && s.Noise == 2, "own EQ and noise stay after waking up");
        });
    }

    [Test] static Task ModernStandbyResumeProbesPollNullHeadset() => Ui.Run(async () =>
    {
        var h = SimulatedHeadset.Demo("nova5");
        Check.Equal(null, h.Model.Family.Poll, "Nova 5 has Poll == null");
        var bus = new SimulatedBus(h);
        var r = new WindowTests.Rig { Station = null, Bus = bus };
        await r.Start("{}");
        try
        {
            await Check.Eventually(() => r.Window.ConnText.Text == "Connected", "Nova 5 connected", 8000);
            int queriesBefore = h.Written.Count;
            // Change battery in the simulated headset while idle (no periodic polling exists for Nova 5).
            h.Answer("b0 01 03 3c 00 00 00 00");
            await r.Window.OnPowerResumeAsync(settleMs: 10);
            await Check.Eventually(() => h.Written.Count > queriesBefore, "one-shot resume probe queried Poll == null headset", 3000);
        }
        finally { r.Window.ForceClose(); }
    });

    [Test] static Task S0ixResumeProbeHandlesIoExceptionAndPolledReadOnlyHeadsets() => Ui.Run(async () =>
    {
        // 1. IOException during NovaProDevice.ProbeOnResumeAsync signals disconnect cleanly without faulting.
        var station = new SimulatedStation();
        using (var dev = station.Open())
        {
            await dev.ReadStateAsync();
            int disconnected = 0;
            dev.Disconnected += () => disconnected++;
            station.FailWrites = true;
            bool ok = await dev.ProbeOnResumeAsync();
            Check.True(!ok && disconnected == 1, "IOException on stale S0ix handle signals disconnect instead of throwing");
        }

        // 2. Polled read-only headsets (e.g., Nova 7 with 60s Poll) are also probed immediately on S0ix resume.
        var h = SimulatedHeadset.Demo("nova7");
        Check.True(h.Model.Family.Poll != null, "Nova 7 has periodic polling");
        var bus = new SimulatedBus(h);
        var r = new WindowTests.Rig { Station = null, Bus = bus };
        await r.Start("{}");
        try
        {
            await Check.Eventually(() => r.Window.ConnText.Text == "Connected", "Nova 7 connected", 8000);
            int queriesBefore = h.Written.Count;
            await r.Window.OnPowerResumeAsync(settleMs: 10);
            await Check.Eventually(() => h.Written.Count > queriesBefore, "one-shot resume probe queried polled read-only headset", 3000);
        }
        finally { r.Window.ForceClose(); }
    });

    [Test] static Task UsbDeviceChangeTriggersImmediateReconnect() => WindowTests.Run("{}", r =>
    {
        r.Station = null;
    }, async r =>
    {
        await Check.Eventually(() => r.Window.ConnText.Text == "Base station not found", "starts disconnected", 5000);
        // Plug in station and trigger WM_DEVICECHANGE arrival without waiting for a long poll interval.
        r.Station = new SimulatedStation();
        r.Window.HandleDeviceChange(MainWindow.DBT_DEVICEARRIVAL);
        await r.Connected();
    });

    // ---- P0 #3: Horizontal scrollbars on 1080p@250% & 768p@175% -------------------------------

    [Test] static Task CompactHighDpiViewportsScrollHorizontallyWithoutClipping() => WindowTests.Run(
        """
        {"Games":[
          {"Name":"Horizon Racer Deluxe","Path":"D:\\A\\racer1.exe"},
          {"Name":"Horizon Racer 2","Path":"D:\\A\\racer2.exe"},
          {"Name":"Horizon Racer 3","Path":"D:\\A\\racer3.exe"},
          {"Name":"Horizon Racer 4","Path":"D:\\A\\racer4.exe"},
          {"Name":"Horizon Racer 5","Path":"D:\\A\\racer5.exe"},
          {"Name":"Horizon Racer 6","Path":"D:\\A\\racer6.exe"},
          {"Name":"Horizon Racer 7","Path":"D:\\A\\racer7.exe"},
          {"Name":"Horizon Racer 8","Path":"D:\\A\\racer8.exe"}
        ]}
        """, _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        // 1080p @ 250% -> 768 x 432 DIPs (usable work area ~ 768 x 408)
        w.KeepWithin(new Size(768, 408));
        (w.Width, w.Height) = (752, 392);
        await Ui.Idle(200);

        Check.Equal(Visibility.Visible, w.HeadsetScroll.ComputedHorizontalScrollBarVisibility, "HeadsetScroll shows horizontal scrollbar at 1080p@250%");
        Check.True(w.HeadsetScroll.ScrollableWidth > 40, $"HeadsetScroll scrolls horizontally ({w.HeadsetScroll.ScrollableWidth:0} px)");
        w.HeadsetScroll.ScrollToRightEnd();
        await Ui.Idle(100);
        var devRect = w.DevicePanel.TransformToAncestor(w.HeadsetScroll).TransformBounds(new Rect(w.DevicePanel.RenderSize));
        Check.True(devRect.Right <= w.HeadsetScroll.ViewportWidth + 24, $"Device settings reachable via horizontal scroll (right={devRect.Right:0}, vw={w.HeadsetScroll.ViewportWidth:0})");

        // Switching away from Headset collapses the inner wrapper so no phantom horizontal scrollbar renders on other tabs.
        w.ShowPage(w.TabGames);
        await Ui.Idle(200);
        Check.Equal(Visibility.Collapsed, w.HeadsetScroll.ComputedHorizontalScrollBarVisibility, "no phantom HeadsetScroll horizontal scrollbar on Games tab");
        Check.Equal(Visibility.Visible, w.PageGames.Scroll.ComputedHorizontalScrollBarVisibility, "GamesPage shows horizontal scrollbar at 1080p@250%");
        Check.Equal(Visibility.Visible, w.PageGames.Scroll.ComputedVerticalScrollBarVisibility, "GamesPage shows vertical scrollbar with 8 games");
        Check.True(w.PageGames.Scroll.ScrollableWidth > 40, $"GamesPage scrolls horizontally ({w.PageGames.Scroll.ScrollableWidth:0} px)");
        w.PageGames.Scroll.ScrollToRightEnd();
        await Ui.Idle(100);
        Check.Near(w.PageGames.Scroll.HorizontalOffset, w.PageGames.HeadingsScroll.HorizontalOffset, 1, "GamesPage headings reach exact max right scroll even with vertical scrollbar");

        w.ShowPage(w.TabMix);
        await Ui.Idle(150);
        Check.Equal(Visibility.Collapsed, w.HeadsetScroll.ComputedHorizontalScrollBarVisibility, "no phantom HeadsetScroll horizontal scrollbar on Mix tab");

        // Empty GamesPage hides both ScrollViewers so no phantom horizontal scrollbar renders under "No games yet".
        w.ShowPage(w.TabGames);
        w.PageGames.ShowGames([], []);
        await Ui.Idle(150);
        Check.Equal(Visibility.Collapsed, w.PageGames.Scroll.Visibility, "empty GamesPage collapses row ScrollViewer");
        Check.Equal(Visibility.Collapsed, w.PageGames.HeadingsScroll.Visibility, "empty GamesPage collapses headings ScrollViewer");
        Check.Equal(Visibility.Visible, w.PageGames.Empty.Visibility, "empty state visible");
    });

    // ---- P1 #1 & P1 #2: High Contrast brushes & Win10 DWM 20 -> 19 fallback -------------------

    [Test] static Task HighContrastBrushesKeepDividersAndDisabledControlsVisible() => Ui.Run(() =>
    {
        foreach (var colors in new[] { Shots.NightSky, Shots.Desert })
        {
            var dict = Theme.Contrast(colors);
            Color Brush(string k) => ((SolidColorBrush)dict[k]).Color;
            Check.True(Brush("Line") != colors.Window, "Line divider is not invisible c.Window in HC");
            Check.Equal(colors.ButtonText, Brush("Line"), "Line uses ControlTextColor in HC");
            Check.Equal(colors.Button, Brush("Subtle"), "Subtle uses ControlColor for button/badge surfaces");
            Check.Equal(colors.Disabled, Brush("Disabled"), "Disabled uses GrayTextColor in HC");
            Check.Equal(colors.Link, Brush("Link"), "Link uses HotTrackColor in HC");
        }

        // Verify Win10 1903/1909 fallback (attr 20 fails -> falls back to attr 19).
        var attrs = new List<int>();
        int hr = Theme.ApplyDarkTitleBar(new IntPtr(1234), dark: true, (_, attr, _) => { attrs.Add(attr); return attr == 20 ? unchecked((int)0x80070057) : 0; });
        Check.Equal(0, hr, "fallback succeeded");
        Check.Equal("20,19", string.Join(",", attrs), "tried 20 then 19");

        // Verify TrayFlyout adds an explicit visible border in High Contrast.
        Theme.Force(Shots.NightSky);
        try
        {
            var f = new TrayFlyout();
            Ui.ShowOffScreen(f);
            f.ApplyBackdrop();
            Check.Equal(new Thickness(1), f.Root.BorderThickness, "TrayFlyout draws crisp border in HC");
            f.ForceClose();
        }
        finally { Theme.Force(null); }
        return Task.CompletedTask;
    });

    // ---- P1 #4, P1 #5, P2 #8, P2 #10: TrayFlyout, VolumeOsd priority & corner fallback --------

    [Test] static Task TrayFlyoutSlidersAndMicMuteWork() => Ui.Run(async () =>
    {
        var f = new TrayFlyout();
        Ui.ShowOffScreen(f);
        try
        {
            Check.True(f.VolSlider.LargeChange > 0 && f.MicSlider.LargeChange > 0 && f.TrSlider.LargeChange > 0, "FlySlider LargeChange > 0 for PageUp/PageDown");
            f.Update(new FlyoutState { Station = true, HeadsetOn = true, MicVolume = 80, MicMuted = false });
            await Ui.Idle();
            int toggled = 0;
            f.MicMuteToggled += () => toggled++;
            Check.True(f.MicMuteBtn.IsEnabled, "mic mute button enabled when headset is live");
            Check.Equal("Mute microphone", UIElementAutomationPeer.CreatePeerForElement(f.MicMuteBtn).GetName());
            Click(f.MicMuteBtn);
            Check.Equal(1, toggled, "clicking mic button raises MicMuteToggled");

            f.Update(new FlyoutState { Station = true, HeadsetOn = true, MicVolume = 80, MicMuted = true, MicMutedHere = true });
            await Ui.Idle();
            Check.Equal("Unmute microphone", UIElementAutomationPeer.CreatePeerForElement(f.MicMuteBtn).GetName());

            // Win10 overflow popup corner fallback (pointer inside work area).
            var topCorner = TrayFlyout.CornerOf(new(0, 0, 1920, 1080), new(0, 40, 1920, 1080), (1700, 120), rightToLeft: false);
            Check.True(!topCorner.Left && topCorner.Top, "Win10 top taskbar overflow opens top-right");
            var leftCorner = TrayFlyout.CornerOf(new(0, 0, 1920, 1080), new(60, 0, 1920, 1080), (120, 900), rightToLeft: false);
            Check.True(leftCorner.Left && !leftCorner.Top, "Win10 left taskbar overflow opens bottom-left");
        }
        finally { f.ForceClose(); }
    });

    [Test] static Task VolumeOsdProtectsPriorityAlertsFromVolumeTicks() => Ui.Run(async () =>
    {
        var osd = new VolumeOsd();
        try
        {
            osd.ShowMessage("Headset battery is low", "12% left");
            await Ui.Idle();
            Check.True(osd.ShowingPriorityMessage, "priority alert active");
            osd.ShowLevel(64, false);
            Check.Equal("Headset battery is low", osd.CurrentLabel, "1.4s volume tick did not overwrite 7s priority alert");
            Check.Equal("12% left", osd.CurrentText);
            var card = (Border)osd.Content;
            Check.True(card.BorderBrush is SolidColorBrush { Color.A: > 0 }, "dark VolumeOsd has a visible border");
        }
        finally { osd.Close(); }
    });

    // ---- P1 #6 & P1 #7: Read-only focus routing, Welcome disconnected copy, Device note, Exit -

    [Test] static Task ReadOnlyHeadsetFocusesVisibleControlsAndNeverCollapsedOnes() => Ui.Run(async () =>
    {
        var bus = new SimulatedBus(SimulatedHeadset.Demo("nova5x"));
        var r = new WindowTests.Rig { Station = null, Bus = bus };
        await r.Start(null); // first launch with Welcome open
        try
        {
            await Check.Eventually(() => r.Window.ConnText.Text == "Connected", "read-only headset connected", 8000);
            r.Window.EndWelcome();
            await Ui.Idle(100);
            Check.Equal(Visibility.Visible, r.Window.PageModel.Visibility, "PageModel visible");
            Check.Equal(Visibility.Collapsed, r.Window.PageHeadset.Visibility, "PageHeadset collapsed");
            Check.True(FocusManager.GetFocusedElement(r.Window) is UIElement u && u.IsVisible, "EndWelcome focused a visible control");

            r.Window.ShowPage(r.Window.TabMic);
            await Ui.Idle(100);
            Check.True(r.Window.PageMic.HeadsetMicNote.Text.Contains("only reads"), "MicPage explains read-only headset");
            Click(r.Window.PageMic.HeadsetPageBtn);
            await Ui.Idle(100);
            Check.True(r.Window.PageModel.IsVisible && FocusManager.GetFocusedElement(r.Window) is UIElement f && f.IsVisible, "Headset page button focused visible control on PageModel");
        }
        finally { r.Window.ForceClose(); }
    });

    [Test] static Task DisconnectedWelcomeAndDeviceSettingsExplainStateClearly() => WindowTests.Run(null, r => r.Station = null, async r =>
    {
        await Check.Eventually(() => r.Window.ConnText.Text == "Base station not found", "disconnected", 6000);
        var w = r.Window;
        Check.True(!w.Welcome!.SoundHint.Text.Contains("you hear each one at once"), "disconnected welcome doesn't claim immediate audio: " + w.Welcome.SoundHint.Text);
        Check.True(w.Welcome.SoundHint.Text.Contains("Connect your base station"), "explains connecting base station");
        w.EndWelcome();
        await Ui.Idle(100);
        Check.True(w.DeviceDisabledNote.IsVisible && w.DeviceDisabledNote.Text.Contains("Connect your base station"), "inline explanation on disabled Device Settings");
        Check.True(w.ExitAppBtn != null && (string)w.ExitAppBtn.Content == "Exit BaseDeck", "in-window Exit button present");
    });

    // ---- P1 #8: Cancellable Import, BlindWindow order/reset, US English copy ------------------

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        }
    }

    [Test] static Task LongImportCanBeCanceledCleanly() => WindowTests.Run("{}", r => r.Web = () => new HangingHandler(), async r =>
    {
        await r.Connected();
        var w = r.Window;
        var found = ShareText.Read("https://www.steelseries.com/deeplink/gg/sonar/config/v1/import?url=" + Convert.ToBase64String("https://community-configs.steelseriescdn.com/v1/abc"u8))!;
        var sw = Stopwatch.StartNew();
        var import = w.ImportAsync(found, null);
        await Check.Eventually(() => w.CancelImportBtn.IsVisible, "Cancel button visible while fetching");
        Click(w.CancelImportBtn);
        await import;
        sw.Stop();
        Check.True(sw.ElapsedMilliseconds < 2000, $"canceled promptly in {sw.ElapsedMilliseconds} ms");
        Check.True(!w.CancelImportBtn.IsVisible, "Cancel button hidden after cancel");
        Check.True(!w.Notices.IsShown("import"), "no error notice on user cancel");
        Check.Equal("Import canceled.", w.ApplyStatus.Text);
    });

    [Test] static Task BlindWindowOrderDisconnectResetAndUsEnglishCopy() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        // US English copy checks across main window & setup
        Check.Equal("Favorites", (string)w.CatFav.Content);
        Check.Equal("License", (string)w.LicenceBtn.Content);
        Check.Equal("Center", (string)w.PageMix.CentreBtn.Content);
        Check.Equal("Refresh", (string)w.PageModel.AgainBtn.Content);
        Check.True(w.SearchHint.Text.Contains("(Ctrl+F)"), "SearchHint shows (Ctrl+F)");
        Check.True(MicPage.Describe(new VoiceEngine(new SimulatedVoice()), new VoicePreferences()).Text.Length > 0, "voice describe");
        Check.Equal("Another app has exclusive access to the mic or virtual cable. Close it to reconnect automatically.",
            DescribeInUse());
        Check.True(Rules.NoRoom(160_000_000, @"C:\").Contains("drive C:. BaseDeck needs about") && Rules.NoRoom(160_000_000, @"C:\").Contains("to install."), "Setup/Rules.cs period and tense fixed");
        Check.True(!RunKeyStart.ProblemOf("\"D:\\Old\\BaseDeck.exe\" --minimized", null, @"C:\Apps\BaseDeck.exe")!.Contains("Untick"), "StartAtSignIn uses US English / Retry");

        // BlindWindow button order [Start] [Cancel] and disconnect Stop -> Close reset
        BlindChoice[] choices = [new("A", [1, 0, 0, 0, 0, 0, 0, 0, 0, 0], "a"), new("B", new double[10], null)];
        var b = new BlindWindow(choices, 0, 1, _ => Task.FromResult(false), () => new SilentPlayer(), TimeSpan.FromMilliseconds(5));
        Ui.ShowOffScreen(b);
        try
        {
            var setupButtons = ((Panel)b.StartBtn.Parent).Children.OfType<Button>().ToList();
            Check.Equal("Start", (string)setupButtons[0].Content, "Start button comes first");
            Check.Equal("Cancel", (string)setupButtons[1].Content, "Cancel button comes second");
            await b.StartAsync();
            await Check.Eventually(() => (string)b.StopBtn.Content == "Close", "disconnect changes Stop to Close", 3000);
        }
        finally { b.Close(); }
    });

    private static string DescribeInUse()
    {
        var v = new SimulatedVoice { Refuse = _ => SoundProblem.InUse };
        using var e = new VoiceEngine(v) { Hurry = 0.01 };
        e.Start(null, null, new VoiceSettings(new VoicePreferences()));
        for (int i = 0; i < 100 && e.State != VoiceState.InUse; i++) Thread.Sleep(10);
        return MicPage.Describe(e, new VoicePreferences()).Text;
    }

    // ---- P2: NoticeBar dedup, OnMicVolume HID gating, Ctrl+1..5 & Ctrl+Shift+Z, bounds --------

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);

    private static void SendChord(Window w, ModifierKeys mods, Key key)
    {
        var keys = new byte[256];
        if (mods.HasFlag(ModifierKeys.Control)) keys[0x11] = keys[0xA2] = 0x80;
        if (mods.HasFlag(ModifierKeys.Shift)) keys[0x10] = keys[0xA0] = 0x80;
        try
        {
            for (int i = 0; i < 20 && Keyboard.Modifiers != mods; i++) SetKeyboardState(keys);
            Check.Equal(mods, Keyboard.Modifiers, "modifiers held");
            w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        }
        finally { SetKeyboardState(new byte[256]); }
    }

    [Test] static Task KeyboardShortcutsAndWindowBoundsPersistenceWork() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        // Ctrl+1..5 tab switching
        SendChord(w, ModifierKeys.Control, Key.D2);
        await Ui.Idle();
        Check.True(w.TabMix.IsChecked == true && w.PageMix.IsVisible, "Ctrl+2 switches to Mix");
        SendChord(w, ModifierKeys.Control, Key.D5);
        await Ui.Idle();
        Check.True(w.TabSettings.IsChecked == true && w.PageSettings.IsVisible, "Ctrl+5 switches to Settings");
        SendChord(w, ModifierKeys.Control, Key.D1);
        await Ui.Idle();
        Check.True(w.TabHeadset.IsChecked == true && w.PageHeadset.IsVisible, "Ctrl+1 returns to Headset");

        // Ctrl+Shift+Z redoes EQ
        double before = w.EqValue(2);
        w.SetBand(2, 5);
        SendChord(w, ModifierKeys.Control, Key.Z);
        Check.Equal(before, w.EqValue(2), "Ctrl+Z undid");
        SendChord(w, ModifierKeys.Control | ModifierKeys.Shift, Key.Z);
        Check.Equal(5.0, w.EqValue(2), "Ctrl+Shift+Z redid");

        // AppSettings.Window round-trip
        var s = AppSettings.Load();
        s.Window = new AppSettings.WindowBounds { Left = 80, Top = 60, Width = 1040, Height = 680, Maximized = false };
        s.Save();
        var loaded = AppSettings.Load();
        Check.True(loaded.Window is { Left: 80, Top: 60, Width: 1040, Height: 680, Maximized: false }, "window bounds persisted in AppSettings");
    });

    [Test] static Task NoticeBarUpdatesWhenKindOrButtonsChangeAndMicGatesOnHid() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        w.Notices.Show("k", NoticeKind.Info, "Same text", ("A", () => { }));
        w.Notices.Show("k", NoticeKind.Warning, "Same text", ("B", () => { }));
        var btn = AccessTests.All<Button>(w.Notices).Single();
        Check.Equal("B", (string)btn.Content, "NoticeBar rebuilt when kind/buttons changed with identical text");
        w.Notices.Remove("k");

        // OnMicVolume gates Windows scalar trim until HID step write confirms.
        r.Audio.Input!.SetLevel(1.0f);
        r.Station!.FailWrites = true;
        w.MicSlider.Value = 55; // step 6 (differs from initial 7) -> HID fails
        await Task.Delay(300);
        Check.Near(1.0, r.Audio.Input.Level!.Value, 0.01, "Windows mic scalar unchanged when HID step write fails");
        r.Station.FailWrites = false;
        w.Notices.Remove("write");
    });

    [Test] static Task InstallDialogFreshDefaultsMatchStudioStandard() => Ui.Run(async () =>
    {
        using var rig = new InstallTests.Rig();
        var fresh = new InstallDialog(rig.Places, "1.1.2");
        Ui.ShowOffScreen(fresh);
        await Ui.Idle(100);
        try
        {
            Check.Equal(true, fresh.Desktop.IsChecked, "Desktop shortcut checked by default");
            Check.Equal(false, fresh.StartMenu.IsChecked, "Start menu shortcut unchecked by default");
            Check.Equal(false, fresh.WithWindows.IsChecked, "Start with Windows unchecked by default");
            Check.Equal(false, fresh.Launch.IsChecked, "Launch when finished unchecked by default");
            Check.Equal(new SetupChoices(rig.Places.Programs, StartMenu: false, Desktop: true, WithWindows: false, Launch: false), fresh.Choices, "fresh SetupChoices");
            Check.Equal(false, SetupCommands.ShouldLaunch(quiet: false, fresh.Choices, startAgain: false), "does not launch by default");

            fresh.Launch.IsChecked = true;
            await Ui.Idle();
            Check.Equal(true, fresh.Choices.Launch, "opting into Launch updates Choices");
            Check.Equal(true, SetupCommands.ShouldLaunch(quiet: false, fresh.Choices, startAgain: false), "launches when checked");
        }
        finally { fresh.Close(); }

        // Upgrade preserves existing shortcut choices while keeping Launch unchecked.
        rig.Unpack("1", "a.dll");
        Setup.Install(rig.Download, rig.Places, "1.1.1", new(rig.Places.Programs, StartMenu: true, Desktop: false, WithWindows: true));
        var upgrade = new InstallDialog(rig.Places, "1.1.2");
        Ui.ShowOffScreen(upgrade);
        await Ui.Idle(100);
        try
        {
            Check.Equal(false, upgrade.Desktop.IsChecked, "upgrade preserves unchecked Desktop");
            Check.Equal(true, upgrade.StartMenu.IsChecked, "upgrade preserves checked Start menu");
            Check.Equal(true, upgrade.WithWindows.IsChecked, "upgrade preserves Start with Windows");
            Check.Equal(false, upgrade.Launch.IsChecked, "upgrade still leaves Launch unchecked");
        }
        finally { upgrade.Close(); }
    });
}

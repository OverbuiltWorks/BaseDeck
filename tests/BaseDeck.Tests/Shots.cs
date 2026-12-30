using System.IO;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Device.Models;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Draws the app's windows, with the simulated headset, to PNG files.</summary>
internal static class Shots
{
    public static int Run(string folder, string? filter)
    {
        bool Want(string name) => filter == null || name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        Ui.Run(async () =>
        {
            if (Want("main"))
                await MainShot(folder, "main", new SimulatedStation());
            if (Want("first"))
                await MainShot(folder, "first", new SimulatedStation());
            if (Want("muted"))
                await MainShot(folder, "muted", new SimulatedStation { MicMuted = true });
            if (Want("selected"))
                await MainShot(folder, "selected", new SimulatedStation());
            if (Want("bottom"))
                await MainShot(folder, "bottom", new SimulatedStation());
            if (Want("small"))
                await MainShot(folder, "small", new SimulatedStation());
            if (Want("disconnected"))
                await MainShot(folder, "disconnected", null);
            foreach (var name in new[] { "dial", "small-dial", "left-dial" })
                if (Want(name)) await MainShot(folder, name, new SimulatedStation { SonarMode = true, ChatMix = true });
            foreach (var page in new[] { "mix", "games", "mic", "settings" })
                if (Want(page)) await MainShot(folder, page, new SimulatedStation());
            if (Want("station"))
            {
                await StationShot(folder, "station", 5, new SimulatedStation { LineOut = 2 });
                await StationShot(folder, "station-small", 0, new SimulatedStation { HeadsetOn = false }, small: true);
                Theme.Force(NightSky);
                await StationShot(folder, "station-contrast", 10, new SimulatedStation { LineOut = 2 });
                Theme.Force(null);
            }
            foreach (var name in new[] { "voice-on", "voice-none", "voice-blocked", "voice-small", "voice-more", "voice-off" })
                if (Want(name)) await MicShot(folder, name);
            foreach (var mix in new[] { "small-mix", "moved-mix", "empty-mix", "small-odd-mix" })
                if (Want(mix)) await MainShot(folder, mix, new SimulatedStation());
            if (Want("games") || filter?.StartsWith("games-") == true) await GameTests.Shots(folder);
            if (Want("contrast"))
            {
                Theme.Force(NightSky);
                foreach (var page in new[] { "contrast", "contrast-mix", "contrast-games", "contrast-mic", "contrast-settings" }) await MainShot(folder, page, new SimulatedStation());
                Theme.Force(null);
            }
            if (filter == null || filter.StartsWith("layout")) await LayoutTests.Shots(folder, filter);
            if (Want("store"))
            {
                AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
                File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
                var w = new MainWindow(new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, FromStore = true });
                Ui.ShowOffScreen(w);
                w.ShowPage(w.TabSettings);
                await Ui.Idle(1500);
                Ui.Save(w, Path.Combine(folder, "store.png"));
                w.Width = w.MinWidth; w.Height = w.MinHeight;
                await Ui.Idle(300);
                w.PageSettings.ScrollToEnd();
                await Ui.Idle(300);
                Ui.Save(w, Path.Combine(folder, "store-small.png"));
                w.ForceClose();
            }
            if (Want("notices"))
            {
                foreach (var (name, colors) in new (string, Theme.ContrastColors?)[] { ("notices", null), ("notices-contrast", Desert) })
                {
                    Theme.Force(colors);
                    var t = new TextWindow("Third-party notices", AboutTexts.Notices);
                    Ui.ShowOffScreen(t);
                    await Ui.Idle(200);
                    Ui.Save(t, Path.Combine(folder, name + ".png"));
                    t.Close();
                }
                Theme.Force(null);
            }
            if (filter == null || Want("model") || filter.StartsWith("model") || filter.StartsWith("writes") || filter == "hotkeys") await ModelShots(folder, Want);
            if (Want("3dsound"))
            {
                const string dolby = "{1459AC38-3875-49BF-BB59-0FE80F4D395D}";
                await SpatialShot(folder, "3dsound-small", new(), null);
                await SpatialShot(folder, "3dsound-dolby", new() { State = new(true, dolby, dolby) }, c => c.SonicBtn.IsChecked = true);
                await SpatialShot(folder, "3dsound-refused", new() { Refuses = "Windows doesn't let other apps change this on your PC." }, c => c.SonicBtn.IsChecked = true);
                Theme.Force(NightSky);
                await SpatialShot(folder, "3dsound-contrast", new(), c => c.AroundBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
                Theme.Force(null);
            }
            if (Want("import"))
            {
                var d = new ImportDialog("Try this one!\nBaseDeck EQ \"Footsteps\": -5 -4 -2.5 0 +0.5 0 +2 +3 +1 -1 dB (32 Hz to 16 kHz)");
                Ui.ShowOffScreen(d);
                await Ui.Idle(200);
                Ui.Save(d, Path.Combine(folder, "import.png"));
                d.Close();
            }
            if (Want("blind"))
            {
                var choices = new[] { new BlindChoice("Balanced", [0, 1, -2.5, -1.5, 0.5, 0, 0.5, 2, 0, 0], "a"), new BlindChoice("No EQ", new double[10], null) };
                var d = new BlindWindow(choices, 0, 1, _ => Task.FromResult(true), () => new Sound.SilentPlayer(), TimeSpan.FromMilliseconds(5));
                Ui.ShowOffScreen(d);
                await Ui.Idle(200);
                Ui.Save(d, Path.Combine(folder, "blind-1.png"));
                await d.StartAsync();
                await d.HearAsync(2);
                await Ui.Idle(200);
                Ui.Save(d, Path.Combine(folder, "blind-2.png"));
                while (d.Test is { Done: false } t) { await d.HearAsync(1); await d.HearAsync(2); d.Answer(t.Round == 5 ? 0 : t.Behind(1) == 0 ? 1 : 2); }
                await Ui.Idle(200);
                Ui.Save(d, Path.Combine(folder, "blind-3.png"));
                d.Close();
            }
            if (Want("traymenu"))
            {
                Directory.CreateDirectory(Presets.PresetLibrary.MineDir);
                var w = new MainWindow(new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero });
                Ui.ShowOffScreen(w);
                await Ui.Idle(2500);
                foreach (var p in w.PresetList.Items.OfType<Presets.EqPreset>().Take(3)) p.IsFavorite = true;
                using var menu = new System.Windows.Forms.ContextMenuStrip();
                w.FillTrayMenu(menu.Items);
                menu.CreateControl();
                menu.Size = menu.PreferredSize;
                menu.PerformLayout();
                using var bmp = new System.Drawing.Bitmap(menu.Width, menu.Height);
                menu.DrawToBitmap(bmp, new(0, 0, menu.Width, menu.Height));
                bmp.Save(Path.Combine(folder, "traymenu.png"));
                w.ForceClose();
            }
            if (Want("install"))
            {
                var places = new Install.SetupPlaces(@"D:\Programs", "", "", new InstallTests.FakeRegistry());
                var d = new InstallDialog(places, "1.1.0");
                Ui.ShowOffScreen(d);
                await Ui.Idle(200);
                Ui.Save(d, Path.Combine(folder, "install.png"));
                d.Choose(@"\\server\share");
                await Ui.Idle(200);
                Ui.Save(d, Path.Combine(folder, "install-no.png"));
                d.Close();
            }
            if (Want("popup"))
            {
                var o = new VolumeOsd();
                o.Fill("Headset battery is low", "12% left. The spare in the base station is at 100%: swap it in.");
                Ui.ShowOffScreen(o);
                await Ui.Idle(200);
                Ui.Save(o, Path.Combine(folder, "popup.png"));
                o.Close();
            }
            if (Want("flyout"))
            {
                var f = new TrayFlyout();
                Ui.ShowOffScreen(f);
                f.Update(new FlyoutState
                {
                    Station = true, HeadsetOn = true, MicMuted = true, Battery = 75, Spare = 100, Volume = 54, VolumeAvailable = true, MicVolume = 70, Mix = 40,
                    Noise = NoiseMode.Transparency, Transparency = 6, Sidetone = 1, EqName = "Playing: Custom EQ",
                });
                await Ui.Idle(200);
                Ui.Save(f, Path.Combine(folder, "flyout.png"));
                f.Update(new FlyoutState
                {
                    Station = true, HeadsetOn = true, Muted = true, Battery = 75, Volume = 54, VolumeAvailable = true, Noise = NoiseMode.Off, EqName = "Playing: Custom EQ",
                    Favorites = Enumerable.Range(1, 30).Select(i => ("k" + i, "Favourite " + i)).ToList(),
                });
                await Ui.Idle(200);
                f.LimitHeight(566); // a small screen
                await Ui.Idle(100);
                Ui.Save(f, Path.Combine(folder, "flyout-many.png"));
                f.ForceClose();
            }
            if (Want("dialogs"))
            {
                foreach (var (name, colors) in new (string, Theme.ContrastColors?)[] { ("", null), ("-contrast", Desert) })
                {
                    Theme.Force(colors);
                    foreach (var (what, d) in new (string, System.Windows.Window)[]
                    {
                        ("dialogs-ask", new AskDialog("Rename preset", "New name for \"Footsteps\":", "Bass", "Rename", _ => "You already have a preset with this name.")),
                        ("dialogs-question", new ConfirmDialog("Delete preset", "Delete \"Footsteps\"? It can't be brought back.", "Delete")),
                    })
                    {
                        Ui.ShowOffScreen(d);
                        await Ui.Idle(200);
                        Ui.Save(d, Path.Combine(folder, what + name + ".png"));
                        d.Close();
                    }
                    AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
                    File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
                    Directory.CreateDirectory(Presets.PresetLibrary.MineDir);
                    var mine = Presets.PresetLibrary.SaveMine("Footsteps", [-5, -4, -2.5, 0, 0.5, 0, 2, 3, 1, -1]);
                    var w = new MainWindow(new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero });
                    Ui.ShowOffScreen(w);
                    var menu = new System.Windows.Controls.ContextMenu(); // without its pop-up, which would come onto the screen
                    menu.BeginInit();
                    menu.EndInit();
                    mine.IsFavorite = true;
                    w.FillPresetMenu(menu, mine);
                    menu.Measure(new(1000, 1000));
                    menu.Arrange(new(menu.DesiredSize));
                    ((System.Windows.Controls.MenuItem)menu.Items[2]).Focus();
                    menu.UpdateLayout();
                    var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)menu.ActualWidth + 1, (int)menu.ActualHeight + 1, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    picture.Render(menu);
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
                    using (var f = File.Create(Path.Combine(folder, $"dialogs-menu{name}.png"))) png.Save(f);
                    w.CatMine.IsChecked = true;
                    await Ui.Idle(1500);
                    Ui.Save(w, Path.Combine(folder, $"dialogs-mine{name}.png"));
                    w.Search.Text = "bass";
                    await Ui.Idle(200);
                    Ui.Save(w, Path.Combine(folder, $"dialogs-search{name}.png"));
                    (w.Width, w.Height) = (w.MinWidth, w.MinHeight);
                    await Ui.Idle(300);
                    Ui.Save(w, Path.Combine(folder, $"dialogs-search-small{name}.png"));
                    w.ForceClose();
                }
                Theme.Force(null);
            }
        }).GetAwaiter().GetResult();
        return 0;
    }

    /// <summary>The headsets that are only read.</summary>
    private static async Task ModelShots(string folder, Func<string, bool> want)
    {
        async Task Shot(string name, SimulatedBus bus, Func<MainWindow, Task>? then = null, string settings = "{}")
        {
            if (!want(name)) return;
            AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
            File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), settings);
            var w = new MainWindow(new AppServices { OpenStation = () => null, Headsets = bus, Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, ReconnectEvery = TimeSpan.FromMilliseconds(300) });
            Ui.ShowOffScreen(w);
            await Ui.Idle(2500);
            if (then != null) await then(w);
            Ui.Save(w, Path.Combine(folder, name + ".png"));
            w.ForceClose();
        }
        foreach (var (demo, create) in SimulatedHeadset.Demos) await Shot("model-" + demo, new SimulatedBus(create()));
        await Shot("model-off", new SimulatedBus(new SimulatedHeadset(HeadsetModels.Find(0x22A1)!, "B0 02 35 00 64 64 00 00 01")));
        await Shot("model-charging", new SimulatedBus(new SimulatedHeadset(HeadsetModels.Find(0x2206)!, "B0 03 01 01 64 32")));
        await Shot("model-silent", new SimulatedBus(new SimulatedHeadset(HeadsetModels.Find(0x2232)!)), _ => Ui.Idle(2500));
        await Shot("model-several", new SimulatedBus(SimulatedHeadset.Demo("nova3"), SimulatedHeadset.Demo("nova5x")));
        await Shot("model-settings", new SimulatedBus(SimulatedHeadset.Demo("nova7")), async w => { w.ShowPage(w.TabSettings); await Ui.Idle(200); });
        await Shot("model-small", new SimulatedBus(SimulatedHeadset.Demo("elite")), async w => { w.Width = w.MinWidth; w.Height = w.MinHeight; await Ui.Idle(300); });
        const string elite = """{"ExperimentalWrites":["2270"]}""";
        await Shot("writes-page", new SimulatedBus(SimulatedHeadset.Demo("elite")), async w => { w.PageModel.WriteBox(0xBD)!.SelectedIndex = 2; await Ui.Idle(1000); }, elite);
        await Shot("writes-off", new SimulatedBus(SimulatedHeadset.Demo("nova7gen2")), async w => { w.ShowPage(w.TabSettings); await Ui.Idle(200); w.WritesCard.BringIntoView(); await Ui.Idle(200); });
        await Shot("writes-settings", new SimulatedBus(SimulatedHeadset.Demo("elite")), async w =>
        {
            w.PageModel.WriteBox(0xBD)!.SelectedIndex = 2;
            await Ui.Idle(1000);
            (w.Width, w.Height) = (w.MinWidth, w.MinHeight);
            w.ShowPage(w.TabSettings);
            await Ui.Idle(200);
            w.WritesCard.BringIntoView();
            await Ui.Idle(200);
        }, elite);
        await Shot("hotkeys", new SimulatedBus(), async w =>
        {
            w.ShowPage(w.TabSettings);
            w.HotkeysCard.KeysButton(Input.HotkeyAction.MixToGame).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Ui.Idle(200);
            w.HotkeysCard.BringIntoView();
            await Ui.Idle(200);
        }, """{"Hotkeys":{"NextPreset":"Ctrl+Alt+Right","MicMute":"Ctrl+Alt+Shift+PageDown","NoiseControl":"Alt+F9"}}""");
        var gone = new SimulatedBus(SimulatedHeadset.Demo("nova7"));
        await Shot("model-gone", gone, async _ => { var h = gone.Headsets[0]; gone.Swap(); h.Unplug(); await Ui.Idle(1000); });
        var wrong = new SimulatedBus();
        wrong.Add(0x2246);
        await Shot("model-wrongport", wrong);
        if (want("model-contrast"))
        {
            Theme.Force(NightSky);
            await Shot("model-contrast", new SimulatedBus(SimulatedHeadset.Demo("elite")));
            Theme.Force(null);
        }
        if (want("model-flyout"))
        {
            var f = new TrayFlyout();
            Ui.ShowOffScreen(f);
            f.Update(new FlyoutState
            {
                Title = "Arctis Nova Elite", Status = "Connected", Station = true, HeadsetOn = true, Battery = 55, BatteryText = "55%", Spare = 100,
                Facts = [("Microphone", "Muted"), ("Game/chat dial", "In the middle"), ("Volume", "70%"), ("Noise control", "Off"), ("Sidetone", "3 of 10"), ("EQ", "Custom")],
            });
            await Ui.Idle(200);
            Ui.Save(f, Path.Combine(folder, "model-flyout.png"));
            f.ForceClose();
        }
        if (want("model-trayicon"))
        {
            // Every state at the sizes for 100, 125, 150, 200 and 300 %, on a dark and on a light taskbar, four times as large.
            (int? Level, bool Charging)[] states = [(null, false), (100, false), (88, false), (50, false), (25, false), (12, false), (0, false), (12, true), (62, true), (100, true)];
            int[] sizes = [16, 20, 24, 32, 48];
            using var all = new System.Drawing.Bitmap(states.Length * 200, sizes.Sum(s => s * 4 + 16) * 2);
            using var g = System.Drawing.Graphics.FromImage(all);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            int y = 0;
            foreach (int back in new[] { 0x1C1C1C, 0xF3F3F3 })
                foreach (int size in sizes)
                {
                    using (var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, back >> 16, back >> 8 & 255, back & 255))) g.FillRectangle(brush, 0, y, all.Width, size * 4 + 16);
                    for (int i = 0; i < states.Length; i++)
                    {
                        using var icon = states[i].Level is int level ? TrayIcon.CreateBattery(level, states[i].Charging, size) : TrayIcon.Create(size);
                        using var bmp = icon.ToBitmap();
                        g.DrawImage(bmp, new System.Drawing.Rectangle(i * 200 + 4, y + 8, size * 4, size * 4));
                    }
                    y += size * 4 + 16;
                }
            all.Save(Path.Combine(folder, "model-trayicon.png"));
        }
    }

    /// <summary>The base station's card, scrolled into view, while it asks about the wireless mode.</summary>
    private static async Task StationShot(string folder, string name, int screenOff, SimulatedStation station, bool small = false)
    {
        AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
        File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), $$"""{"ScreenOffMinutes":{{screenOff}}}""");
        var w = new MainWindow(new AppServices { OpenStation = station.Open, Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, StartAtSignIn = new WindowTests.FakeStart(screenOff == 5) });
        Ui.ShowOffScreen(w);
        if (small) { w.Width = w.MinWidth; w.Height = w.MinHeight; }
        await Ui.Idle(2500);
        w.ShowPage(w.TabSettings);
        await Ui.Idle(300);
        if (station.HeadsetOn) w.BaseStation.WirelessRange.IsChecked = true;
        w.PageSettings.ScrollToEnd();
        await Ui.Idle(200);
        Ui.Save(w, Path.Combine(folder, name + ".png"));
        w.ForceClose();
    }

    /// <summary>The 3D sound card in the smallest window.</summary>
    private static async Task SpatialShot(string folder, string name, Sound.SimulatedSpatialSound windows, Action<SpatialCard>? then)
    {
        AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
        File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), """{"WelcomeSeen":true}""");
        var w = new MainWindow(new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, Spatial = windows });
        Ui.ShowOffScreen(w);
        (w.Width, w.Height) = (w.MinWidth, w.MinHeight);
        w.ShowPage(w.TabSettings);
        await Ui.Idle(500);
        then?.Invoke(w.Spatial);
        await Ui.Idle(1500);
        w.Spatial.BringIntoView();
        await Ui.Idle(200);
        Ui.Save(w, Path.Combine(folder, name + ".png"));
        w.ForceClose();
    }

    /// <summary>Windows 11's contrast theme "Night sky".</summary>
    internal static readonly Theme.ContrastColors NightSky = new(Hex("#000000"), Hex("#FFFFFF"), Hex("#D6B4FD"), Hex("#2B2B2B"), Hex("#000000"), Hex("#FFEE32"), Hex("#A6A6A6"), Hex("#8080FF"));
    /// <summary>Windows 11's contrast theme "Desert": dark on light.</summary>
    internal static readonly Theme.ContrastColors Desert = new(Hex("#FFFAEF"), Hex("#3D3D3D"), Hex("#903909"), Hex("#FFF5E3"), Hex("#FFFAEF"), Hex("#202020"), Hex("#676767"), Hex("#1C5E75"));
    private static System.Windows.Media.Color Hex(string s) => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(s);

    /// <summary>The Microphone page while it works, before there is a cable, and when something is in the way.</summary>
    private static async Task MicShot(string folder, string name)
    {
        AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
        File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), name is "voice-on" or "voice-blocked" or "voice-small" ? """{"Voice":{"On":true}}""" : name == "voice-off" ? """{"Voice":{"Used":true}}""" : "{}");
        var voice = new Sound.SimulatedVoice(cable: name != "voice-none") { ListeningPrograms = ["Discord"] };
        if (name == "voice-blocked") { voice.Refuse = id => id == Sound.SimulatedVoice.HeadsetMicrophone ? Sound.SoundProblem.Blocked : null; voice.DefaultId = Sound.SimulatedVoice.CableInput; }
        var w = new MainWindow(new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, Voice = voice, StartAtSignIn = new WindowTests.FakeStart(true) });
        Ui.ShowOffScreen(w);
        if (name == "voice-small") { w.Width = w.MinWidth; w.Height = w.MinHeight; }
        w.ShowPage(w.TabMic);
        if (name == "voice-more") { w.PageMic.OnMore(w, new()); w.PageMic.OnRecord(w, new()); w.PageMic.Scroll.ScrollToEnd(); }
        if (name == "voice-off") { voice.Refuse = _ => Sound.SoundProblem.Blocked; w.PageMic.OnRecord(w, new()); }
        await Ui.Idle(2600);
        Ui.Save(w, Path.Combine(folder, name + ".png"));
        w.ForceClose();
    }

    private static SimulatedMix.Session? _closing;
    /// <summary>One that insists on its level, one that is muted, and one that ends while turned down.</summary>
    private static SimulatedMix OddPrograms()
    {
        var m = SimulatedMix.WithPrograms();
        m.Start(@"C:\Demo\Player.exe", "A music player with a long name", 0.7f).Reaction = _ => 0.7f;
        m.Start(@"C:\Demo\Film.exe", "Film").IsMuted = true;
        _closing = m.Start(@"C:\Demo\Racer.exe", "Racer");
        return m;
    }

    private static async Task MainShot(string folder, string name, SimulatedStation? station)
    {
        AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-shots-").FullName;
        if (name != "first") File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
        var audio = new SimulatedAudio();
        if (name == "empty-mix") audio.SetDefault("speakers");
        var w = new MainWindow(new AppServices { OpenStation = () => station?.Open(), Audio = audio, ShowTray = false, StartTime = TimeSpan.Zero,
            Mix = name == "empty-mix" ? () => { var m = new SimulatedMix(); m.Start("Discord.exe", endpoint: "Speakers"); return m; } : name == "small-odd-mix" ? OddPrograms : SimulatedMix.WithPrograms });
        Ui.ShowOffScreen(w);
        if (name.StartsWith("small")) { w.Width = w.MinWidth; w.Height = w.MinHeight; }
        await Ui.Idle(2500);
        if (name.Split('-')[^1] switch { "mix" => w.TabMix, "games" => w.TabGames, "mic" => w.TabMic, "settings" => w.TabSettings, _ => null } is { } tab) { w.ShowPage(tab); await Ui.Idle(300); }
        if (name == "moved-mix") { await w.ChooseMixDialAsync(true); w.MoveMix(40); await Ui.Idle(300); }
        if (name == "small-odd-mix")
        {
            w.MoveMix(40);
            await Ui.Idle(300);
            _closing!.End();
            await Ui.Idle(800);
        }
        if (name == "left-dial") WindowTests.Press(w, "Leave it");
        if (name is "bottom" or "left-dial") { ((System.Windows.Controls.ScrollViewer)w.DevicePanel.Parent).ScrollToEnd(); await Ui.Idle(200); }
        if (name == "selected") { w.PresetList.SelectedIndex = 1; await Ui.Idle(500); }
        if (name == "muted") { w.MuteBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Ui.Idle(200); }
        Ui.Save(w, Path.Combine(folder, name + ".png"));
        w.ForceClose();
    }
}

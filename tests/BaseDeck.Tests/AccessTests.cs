using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BaseDeck.Device;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Usable with the keyboard, a screen reader and weaker eyes.</summary>
internal static class AccessTests
{
    internal static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    internal static void CheckControls(Window w, int atLeast = 10)
    {
        var controls = All<Control>(w).Where(c => c.TemplatedParent == null && c is Button or RadioButton or CheckBox or Slider or TextBox or ListBox or ComboBox or System.Windows.Controls.Primitives.ToggleButton).ToList();
        Check.True(controls.Count > atLeast, "found the controls");
        foreach (var c in controls)
        {
            string what = $"{w.GetType().Name}: {c.GetType().Name} {c.Name} {(c as ContentControl)?.Content}";
            Check.True(c.Focusable, what + " can be reached with the keyboard");
            var name = UIElementAutomationPeer.CreatePeerForElement(c)?.GetName();
            Check.True(!string.IsNullOrWhiteSpace(name) && !name.Any(ch => ch is >= '\uE000' and <= '\uF8FF'), $"{what} has a name for screen readers, not \"{name}\"");
        }
        var twice = controls.Where(c => c is RadioButton or Slider).GroupBy(c => UIElementAutomationPeer.CreatePeerForElement(c)!.GetName()).Where(g => g.Count() > 1).Select(g => g.Key);
        Check.Equal("", string.Join(", ", twice), "names used twice");
    }

    [Test] static Task EveryControlHasANameAndCanBeReached() => Ui.Run(async () =>
    {
        File.WriteAllText(Path.Combine(AppEnv.DataDir, "settings.json"), "{}"); // not the first launch, which covers everything
        var w = new MainWindow(new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new Audio.SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero });
        Ui.ShowOffScreen(w);
        await Ui.Idle(500);
        foreach (var tab in Tabs(w))
        {
            w.ShowPage(tab);
            await Ui.Idle(200);
            Check.True(w.Welcome == null, "the page itself, not the welcome");
            CheckControls(w, 5);
        }
        w.ForceClose();

        w = new MainWindow(OnlyRead());
        Ui.ShowOffScreen(w);
        await Ui.Idle(1000);
        Check.Equal(Visibility.Visible, w.PageModel.Visibility, "page of a headset that is only read");
        CheckControls(w, 5);
        w.ForceClose();

        var f = new TrayFlyout();
        Ui.ShowOffScreen(f);
        f.Update(new FlyoutState { Station = true, HeadsetOn = true, Noise = NoiseMode.Transparency, Favorites = [("a|b", "A favourite")] });
        await Ui.Idle();
        CheckControls(f);
        f.ForceClose();
    });

    [Test] static Task ButtonsAreLargeEnoughForAFinger() => WindowTests.Run("""{"Games":[{"Name":"Racer","Path":"C:\\Demo\\Racer.exe"}]}""", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        var small = new List<string>();
        foreach (var tab in Tabs(w))
        {
            w.ShowPage(tab);
            await Ui.Idle(200);
            foreach (var c in All<System.Windows.Controls.Primitives.ButtonBase>(w).Where(c => c.IsVisible && c.TemplatedParent is null or ListBoxItem or ContentPresenter && c is Button or System.Windows.Controls.Primitives.ToggleButton and not CheckBox))
                if (c.ActualWidth < 24 || c.ActualHeight < 24) small.Add($"{tab.Content}: {c.Name} {UIElementAutomationPeer.CreatePeerForElement(c)?.GetName()} {c.ActualWidth:0} x {c.ActualHeight:0}");
        }
        Check.Equal("", string.Join(", ", small), "smaller than 24 x 24");
        w.ShowPage(w.TabHeadset);
        await Ui.Idle();
        var star = All<System.Windows.Controls.Primitives.ToggleButton>(w.PresetList).First();
        Check.True(star.ActualWidth >= 32 && star.ActualHeight >= 32, $"star {star.ActualWidth:0} x {star.ActualHeight:0}");
    });

    // ---- Finger --------------------------------------------------------------------------------------

    private sealed class Finger(int id, Window w) : TouchDevice(id)
    {
        private Point _at;
        /// <summary>WPF took it for scrolling, and didn't give it back. Every other touch acts as the mouse, which is what moves a slider.</summary>
        public bool Scrolls;
        protected override void OnManipulationStarted() { base.OnManipulationStarted(); Scrolls = true; }
        protected override void OnManipulationEnded(bool cancel) { base.OnManipulationEnded(cancel); if (cancel) Scrolls = false; }
        public override TouchPoint GetTouchPoint(IInputElement? relativeTo)
        {
            var p = relativeTo is Visual v ? w.TransformToDescendant(v)?.Transform(_at) ?? _at : _at;
            return new(this, p, new(p, new Size(1, 1)), TouchAction.Move);
        }
        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement? relativeTo) => [GetTouchPoint(relativeTo)];
        private void Down(Point p) { _at = p; SetActiveSource(PresentationSource.FromVisual(w)); Activate(); ReportDown(); }

        private static int _next = 100;
        public static async Task<Finger> Swipe(Window w, Point from, double by)
        {
            var f = new Finger(_next++, w);
            f.Down(from);
            for (int i = 1; i <= 20; i++) { f._at = new(from.X, from.Y + by * i / 20); f.ReportMove(); await Ui.Idle(10); }
            f.ReportUp();
            f.Deactivate();
            await Ui.Idle(300);
            return f;
        }
    }

    private static IEnumerable<ScrollViewer> Areas(DependencyObject root) => All<ScrollViewer>(root).Where(s => s.TemplatedParent == null);

    [Test] static Task AFingerScrollsEveryPage() => WindowTests.Run("""{"Games":[{"Name":"A","Path":"D:\\A\\a.exe"},{"Name":"B","Path":"D:\\B\\b.exe"},{"Name":"C","Path":"D:\\C\\c.exe"},{"Name":"D","Path":"D:\\D\\d.exe"},{"Name":"E","Path":"D:\\E\\e.exe"},{"Name":"F","Path":"D:\\F\\f.exe"},{"Name":"G","Path":"D:\\G\\g.exe"},{"Name":"H","Path":"D:\\H\\h.exe"},{"Name":"I","Path":"D:\\I\\i.exe"}]}""", r => r.Mix = Audio.SimulatedMix.WithPrograms, async r =>
    {
        await r.Connected();
        var w = r.Window;
        (w.Width, w.Height) = (w.MinWidth, w.MinHeight);
        int scrolled = 0;
        foreach (var tab in Tabs(w))
        {
            w.ShowPage(tab);
            await Ui.Idle(400);
            foreach (var s in Areas(w).Where(s => s.IsVisible && s.ScrollableHeight > 1))
            {
                var place = s.TransformToAncestor(w).TransformBounds(new Rect(s.RenderSize));
                var f = await Finger.Swipe(w, new(place.Left + 6, place.Bottom - 20), -Math.Min(200, place.Height - 40));
                Check.True(s.VerticalOffset > 0 && f.Scrolls, $"a finger scrolls {tab.Content} {s.Name}, where {s.ScrollableHeight:0} are hidden");
                scrolled++;
            }
        }
        Check.True(scrolled >= 5, $"looked at every page, {scrolled}");
        // The first launch, a headset that is only read, and the pop-up.
        foreach (DependencyObject page in new DependencyObject[] { new WelcomePage(), new ModelPage(), new TrayFlyout() })
            Check.True(LogicalTreeHelper.GetChildren(page).OfType<DependencyObject>().SelectMany(Logical).OfType<ScrollViewer>().Single().PanningMode == PanningMode.VerticalOnly, page.GetType().Name);
        static IEnumerable<DependencyObject> Logical(DependencyObject o) => LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().SelectMany(Logical).Prepend(o);
    });

    [Test] static Task AFingerOnAnUprightSliderDoesNotScroll() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        (w.Width, w.Height) = (w.MinWidth, w.MinHeight);
        for (int i = 0; i < 3; i++) w.Notices.Show("test" + i, NoticeKind.Info, "A message.\nWith two lines.");
        async Task Drag(Panel host, ScrollViewer area)
        {
            await Ui.Idle(300);
            var slider = All<Slider>(host).First();
            slider.BringIntoView();
            await Ui.Idle(300);
            double was = area.VerticalOffset;
            Check.True(area.ScrollableHeight > 1, "it could scroll");
            var middle = slider.TransformToAncestor(w).Transform(new Point(slider.ActualWidth / 2, slider.ActualHeight / 2));
            Check.True(w.InputHitTest(middle) is DependencyObject hit && slider.IsAncestorOf(hit), "the finger lands on it");
            foreach (int by in new[] { 40, -40 })
            {
                var f = await Finger.Swipe(w, middle, by);
                Check.True(area.VerticalOffset == was && !f.Scrolls, $"the page stays ({was:0} to {area.VerticalOffset:0}) and the slider gets the finger ({!f.Scrolls})");
            }
        }
        await Drag(w.SliderHost, w.HeadsetScroll);
        w.ShowPage(w.TabMic);
        w.PageMic.OnMore(w, new());
        await Drag(w.PageMic.BandHost, w.PageMic.Scroll);
    });

    [Test] static Task TheFirstLaunchCanBeDoneWithTheKeyboard() => WindowTests.Run(null, _ => { }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Welcome!.Sounds.IsEnabled, "ready");
        CheckControls(r.Window, 8);
        Check.True(All<Control>(r.Window).Where(c => c.IsVisible && c is Button or RadioButton or CheckBox or Slider).All(c => c.IsDescendantOf(r.Window.Welcome!)), "nothing behind it can be reached");
        foreach (var colors in new Theme.ContrastColors?[] { null, Shots.NightSky, Shots.Desert })
        {
            Theme.Force(colors);
            await Ui.Idle(100);
            CheckContrast(r.Window, "the welcome");
        }
        Theme.Force(null);
    });

    /// <summary>With a headset that has everything there is to show, and one that is asked only on request.</summary>
    private static AppServices OnlyRead(string demo = "nova5x") => new()
    {
        OpenStation = () => null, Headsets = new Device.Models.SimulatedBus(Device.Models.SimulatedHeadset.Demo(demo)), Audio = new Audio.SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero, GgRunning = () => true,
    };

    internal static RadioButton[] Tabs(MainWindow w) => [w.TabHeadset, w.TabMix, w.TabGames, w.TabMic, w.TabSettings];

    [Test] static Task TheLevelMetersAreQuiet() => WindowTests.Run("{}", _ => { }, r =>
    {
        foreach (var meter in new[] { r.Window.PageMic.LevelBefore, r.Window.PageMic.LevelAfter })
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(meter)!;
            Check.True(peer.GetName().StartsWith("Level of") && peer.GetPattern(PatternInterface.RangeValue) == null, "a name, but no value to follow many times a second");
        }
        return Task.CompletedTask;
    });

    /// <summary>Text as it is really drawn, on every page and in every theme: against the nearest solid background behind it.</summary>
    [Test] static Task TextCanBeReadInEveryTheme() => Ui.Run(async () =>
    {
        try
        {
            foreach (var theme in new Theme.ContrastColors?[] { null, Shots.NightSky, Shots.Desert })
            foreach (var model in new[] { null, "elite", "nova5x" })
            {
                Theme.Force(theme);
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.DataDir, "settings.json"), GameTests.Settings); // so the list of games isn't empty
                var w = new MainWindow(model != null ? OnlyRead(model) : new AppServices { OpenStation = () => new SimulatedStation().Open(), Audio = new Audio.SimulatedAudio(), ShowTray = false, StartTime = TimeSpan.Zero });
                Ui.ShowOffScreen(w);
                await Ui.Idle(700);
                foreach (var tab in model == null ? Tabs(w) : [w.TabHeadset])
                {
                    w.ShowPage(tab);
                    await Ui.Idle(100);
                    if (tab == w.TabHeadset) { w.PresetList.SelectedIndex = 0; await Ui.Idle(200); }
                    CheckContrast(w, $"{tab.Content} {(theme == null ? "dark" : "contrast")}");
                }
                w.ForceClose();
            }
        }
        finally { Theme.Force(null); System.IO.File.Delete(System.IO.Path.Combine(AppEnv.DataDir, "settings.json")); }
    });

    private static void CheckContrast(Window w, string where)
    {
        int seen = 0;
        foreach (var t in All<TextBlock>(w).Where(t => t.IsVisible && t.Text.Trim().Length > 0 && t.IsEnabled && !t.Text.Any(ch => ch is >= '\uE000' and <= '\uF8FF')))
        {
            if (t.Foreground is not SolidColorBrush { Color: var text }) continue;
            Color? back = null;
            for (DependencyObject? o = t; o != null && back == null; o = VisualTreeHelper.GetParent(o))
                back = (o switch { Border b => b.Background, Panel p => p.Background, Window x => x.Background, _ => null }) is SolidColorBrush { Color: { A: 255 } solid } ? solid : null;
            if (back is not { } behind) continue;
            double a = Luminance(text), b2 = Luminance(behind), ratio = (Math.Max(a, b2) + 0.05) / (Math.Min(a, b2) + 0.05);
            Check.True(ratio >= 4.5, $"\"{t.Text}\" ({text} on {behind}) is readable on {where} ({ratio:0.0}:1)");
            seen++;
        }
        Check.True(seen > 5, $"looked at text on {where}");
    }

    private static double Luminance(Color c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    [Test] static Task TextCanBeRead() => Ui.Run(() =>
    {
        Color C(string key) => key == "White" ? Colors.White : ((SolidColorBrush)Application.Current.Resources[key]).Color;
        foreach (var (text, back) in new[] { ("Fg", "Panel"), ("Fg", "PanelHi"), ("Fg", "Line"), ("Dim", "Panel"), ("Dim", "Bg"), ("Dim", "PanelHi"), ("White", "AccentFill"), ("Fg", "AccentFill"), ("Fg", "AccentDim"), ("Warn", "Panel"), ("Bad", "PanelHi") })
        {
            double a = Luminance(C(text)), b = Luminance(C(back)), ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Check.True(ratio >= 4.5, $"{text} on {back} is readable ({ratio:0.0}:1)");
        }
        return Task.CompletedTask;
    });
}

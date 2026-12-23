using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BaseDeck.Device;
using BaseDeck.Presets;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Presets in the list, the questions about them, and what is said when something has happened.</summary>
internal static class DialogTests
{
    private static void Preset(string name, double first)
    {
        Directory.CreateDirectory(PresetLibrary.MineDir);
        PresetLibrary.SaveMine(name, [first, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
    }

    private static Task Run(string settings, Action<WindowTests.Rig> setup, Func<WindowTests.Rig, Task> test) => WindowTests.Run(settings, r => { r.BeforeStart = Fresh; setup(r); }, async r =>
    {
        try { await test(r); }
        finally { Prompt.Show = w => w.ShowDialog(); Fresh(); }
    });
    private static void Fresh() { if (Directory.Exists(PresetLibrary.MineDir)) Directory.Delete(PresetLibrary.MineDir, true); }

    private static EqPreset P(MainWindow w, string name) => w.PresetList.Items.OfType<EqPreset>().First(p => p.Name == name);
    private static ListBoxItem Item(MainWindow w, EqPreset p)
    {
        w.PresetList.ScrollIntoView(p);
        w.PresetList.UpdateLayout();
        return (ListBoxItem)w.PresetList.ItemContainerGenerator.ContainerFromItem(p);
    }
    private static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent));
    private static bool Press(UIElement on, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(on)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        on.RaiseEvent(e);
        return e.Handled;
    }

    /// <summary>The next dialogs are shown for real, modal, but off the screen, and get these answers.</summary>
    private static List<string> Answer(params Action<Window>[] answers)
    {
        var titles = new List<string>();
        var left = new Queue<Action<Window>>(answers);
        Prompt.Show = w =>
        {
            titles.Add(w.Title);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = w.Top = -6000;
            w.ShowActivated = false;
            if (left.Count == 0) { w.Close(); return false; }
            var answer = left.Dequeue();
            w.Dispatcher.InvokeAsync(() => { try { answer(w); } finally { if (w.IsVisible) w.Close(); } }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return w.ShowDialog();
        };
        return titles;
    }
    private static Action<Window> Type(string text) => w => { var d = (AskDialog)w; d.Box.Text = text; if (d.Ok.IsEnabled) Click(d.Ok); };
    private static readonly Action<Window> Yes = w => Click(((ConfirmDialog)w).Yes);
    private static readonly Action<Window> Enter = w =>
    {
        var d = (ConfirmDialog)w;
        Check.True(d.No.IsDefault && d.No.IsCancel && !d.Yes.IsDefault && FocusManager.GetFocusedElement(d) == d.No, "Enter and Esc are both the safe answer");
        Click(d.No);
    };

    // ---- every-window-13

    [Test] static Task QuestionsAreAskedByTheAppAndEnterIsSafe() => Run("{}", r => r.BeforeStart += () => { Preset("A", 1); Preset("B", 2); }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        var a = P(w, "A");
        Item(w, a).Focus();
        var asked = Answer(Enter, Yes);
        Check.True(Press(Item(w, a), Key.Delete), "the key is used");
        Check.True(File.Exists(a.FilePath), "Enter keeps it");
        Press(Item(w, a), Key.Delete);
        Check.True(!File.Exists(a.FilePath) && P(w, "B") != null, "deleted");
        Check.Equal("Delete preset,Delete preset", string.Join(",", asked));
        Check.True(FocusManager.GetFocusedElement(w) is ListBoxItem { DataContext: EqPreset }, "the keyboard stays in the list");

        // Saving under a name that is taken.
        w.SetBand(0, 7);
        asked = Answer(Type("b"), Enter, Type("b"), Yes);
        Click(w.SaveBtn);
        Check.Equal(2.0, P(w, "B").HardwareGains[0], "kept");
        Click(w.SaveBtn);
        Check.Equal(7.0, P(w, "b").HardwareGains[0], "replaced");
        Check.Equal("Save preset,Save preset,Save preset,Save preset", string.Join(",", asked));

        // Putting the headset's old settings back.
        await Task.Delay(500); // what was saved plays
        var before = r.Station!.Written.Count(x => !StationProtocol.IsQuery(x.Payload[0]));
        asked = Answer(Enter);
        Click(w.RestoreBtn);
        await Task.Delay(300);
        Check.Equal("Put old settings back", string.Join(",", asked));
        Check.Equal(before, r.Station.Written.Count(x => !StationProtocol.IsQuery(x.Payload[0])), "nothing sent");
    });

    // ---- first-days-6

    [Test] static Task ANameIsNeededAndSuggested() => Run("{}", r => r.BeforeStart += () => Preset("Taken", 1), async r =>
    {
        await r.Connected();
        var w = r.Window;
        string suggested = "";
        void Look(Window d)
        {
            var ask = (AskDialog)d;
            suggested = ask.Box.Text;
            ask.Box.Text = "   ";
            Check.True(!ask.Ok.IsEnabled && ask.Ok.IsDefault && ask.No.IsCancel, "nothing to save under");
            ask.Box.Text = "x";
            Check.True(ask.Ok.IsEnabled, "a name");
        }
        w.PresetList.SelectedItem = P(w, "Warm");
        await Check.Eventually(() => w.PresetTitle.Text == "Warm" && w.EqValue(0) == P(w, "Warm").HardwareGains[0], "plays");
        Answer(Look, Look);
        Click(w.SaveBtn);
        Check.Equal("", suggested, "unchanged");
        w.SetBand(3, 5);
        Click(w.SaveBtn);
        Check.Equal("Warm (edited)", suggested);
        Answer(d =>
        {
            var ask = (AskDialog)d;
            Check.Equal("Taken", ask.Box.Text);
            ask.Box.Text = "WARM";
            Check.True(ask.Ok.IsEnabled && !ask.Note.IsVisible, "BaseDeck's own names are free");
        });
        Press(Item(w, P(w, "Taken")), Key.F2);
    });

    [Test] static Task EverythingFollowsANewName() => Run("""
        {"Favorites":["BaseDeck|Warm","My presets|Old","My presets|Other"],"LastPresetKey":"My presets|Old","LastPreset":"Old",
         "Games":[{"Name":"Racer","Path":"C:\\Demo\\Racer.exe","Preset":"My presets|Old","PresetFile":"Old.json"}]}
        """, r => r.BeforeStart += () => { Preset("Old", 3); Preset("Other", 4); }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        var old = P(w, "Old");
        w.PresetList.SelectedItem = old;
        await Check.Eventually(() => w.EqValue(0) == 3 && r.Station!.Eq[0] == 26, "plays");
        await Task.Delay(300);
        w.SetBand(0, 6);
        Item(w, old).Focus();
        string refused = "";
        var asked = Answer(d => { var ask = (AskDialog)d; ask.Box.Text = "OTHER"; refused = ask.Ok.IsEnabled ? "" : ask.Note.Text; }, Type(" New one "));
        Check.True(Press(Item(w, old), Key.F2), "F2");
        Check.Equal("You already have a preset with this name.", refused);
        Press(Item(w, old), Key.F2);
        Check.Equal("Rename preset,Rename preset", string.Join(",", asked));

        var p = P(w, "New one");
        Check.True(p.FilePath == old.FilePath && p.IsFavorite && w.PresetList.SelectedItem == p, "the same preset, still chosen");
        Check.Equal("New one (edited)", w.PresetTitle.Text);
        Check.Equal(6.0, w.EqValue(0), "the EQ is left alone");
        Check.True(FocusManager.GetFocusedElement(w) is ListBoxItem { DataContext: EqPreset x } && x == p, "the keyboard stays on it");
        var s = AppSettings.Load();
        Check.Equal("BaseDeck|Warm,My presets|New one,My presets|Other", string.Join(",", s.Favorites), "favourites, in their order");
        Check.Equal("My presets|New one,New one", s.LastPresetKey + "," + s.LastPreset);
        Check.Equal("My presets|New one,Old.json", s.Games[0].Preset + "," + s.Games[0].PresetFile);
        Click(w.UndoBtn);
        Check.Equal("New one", w.PresetTitle.Text, "undo knows it under its new name");
        Answer(Type("NEW ONE"));
        Press(Item(w, p), Key.F2);
        Check.Equal("NEW ONE", P(w, "NEW ONE").Name, "only capitals");
        Check.True(!Press(Item(w, P(w, "Warm")), Key.F2), "not for BaseDeck's own");

        // Found by its old name only.
        w.Search.Text = "new one";
        Answer(Type("Third"));
        Item(w, P(w, "NEW ONE")).Focus();
        Press(Item(w, P(w, "NEW ONE")), Key.F2);
        Check.True(P(w, "Third") != null && w.Search.Text == "", "still in view");
        await Task.Delay(200);
    });

    [Test] static Task ThePresetMenuDoesWhatItSays() => Run("{}", r => r.BeforeStart += () => Preset("Mine", 3), async r =>
    {
        await r.Connected();
        var w = r.Window;
        var menu = Item(w, P(w, "Mine")).ContextMenu;
        Check.True(menu != null, "there is a menu for a right-click, Shift+F10 and the menu key");
        Check.True(Item(w, P(w, "Warm")).ContextMenu != menu, "each has its own: with the menu open, the list marks the presets whose menu that is");
        string Texts(EqPreset p) { w.FillPresetMenu(menu!, p); return string.Join(",", menu!.Items.Cast<MenuItem>().Select(i => (i.Header + " " + i.InputGestureText).Trim())); }
        void Choose(EqPreset p, int item) { w.FillPresetMenu(menu!, p); ((MenuItem)menu!.Items[item]).RaiseEvent(new(MenuItem.ClickEvent)); }
        Check.Equal("_Share,_Favourite", Texts(P(w, "Warm")));
        Check.Equal("_Rename… F2,_Share,_Favourite,_Delete… Del", Texts(P(w, "Mine")));

        // Right-clicking doesn't play it.
        var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent };
        Item(w, P(w, "Mine")).RaiseEvent(press);
        Check.True(press.Handled && w.PresetList.SelectedItem == null, "only the menu");

        Choose(P(w, "Mine"), 1);
        Check.True(r.Copied!.StartsWith("BaseDeck EQ \"Mine\": +3 "), r.Copied);
        Choose(P(w, "Mine"), 2);
        Check.True(P(w, "Mine").IsFavorite && AppSettings.Load().Favorites.Contains("My presets|Mine"), "favourite");
        Check.True(Texts(P(w, "Mine")).Length > 0 && ((MenuItem)menu!.Items[2]).IsChecked, "ticked");
        Choose(P(w, "Mine"), 2);
        Check.True(!AppSettings.Load().Favorites.Contains("My presets|Mine"), "not any more");
        Answer(Type("Renamed"), Yes);
        Choose(P(w, "Mine"), 0);
        Choose(P(w, "Renamed"), 3);
        Check.True(!w.PresetList.Items.OfType<EqPreset>().Any(p => p.Source == PresetSource.Mine), "renamed, then deleted");
    });

    // ---- first-days-5

    [Test] static Task SearchingForWhatAPresetIsForFindsIt() => Run("{}", _ => { }, async r =>
    {
        var w = r.Window;
        var some = P(w, "Warm");
        string word = some.Description!.Split(' ', '.', ',').First(x => x.Length > 5 && !some.Name.Contains(x, StringComparison.OrdinalIgnoreCase));
        w.Search.Text = word;
        Check.True(w.PresetList.Items.Contains(some), $"\"{word}\" finds {some.Name}");
        w.Search.Text = "zzz";
        Check.Equal("No preset matches \"zzz\".", w.EmptyText.Text);
        w.CatMine.IsChecked = true;
        await Ui.Idle();
        Check.Equal("Nothing in My presets matches \"zzz\".", w.EmptyText.Text);
        double Top(FrameworkElement e) => e.TransformToAncestor(w).Transform(new Point()).Y;
        Check.True(w.EmptyText.IsVisible && Top(w.EmptyText) - Top(w.PresetList) is >= 0 and < 20, "where the presets would be");
    });

    // ---- first-days-14

    private sealed class Waiting(Task<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => answer;
    }

    private static TaskCompletionSource<HttpResponseMessage> _answer = new();

    [Test] static Task FetchingALinkIsShownAndAnOldErrorGoes() => Run("{}", r => r.Web = () => new Waiting(_answer.Task), async r =>
    {
        await r.Connected();
        var w = r.Window;
        var found = ShareText.Read("https://www.steelseries.com/deeplink/gg/sonar/config/v1/import?url=" + Convert.ToBase64String("https://community-configs.steelseriescdn.com/v1/abc"u8))!;
        w.ApplyStatus.Text = "Applied";
        var import = w.ImportAsync(found, null);
        Check.Equal("Getting the preset…", w.ApplyStatus.Text);
        _answer.SetException(new HttpRequestException("offline"));
        await import;
        Check.True(w.Notices.IsShown("import") && w.ApplyStatus.Text == "Applied", "the error, and what stood there before: " + w.ApplyStatus.Text);
        _answer = new();
        import = w.ImportAsync(found, null);
        Check.True(!w.Notices.IsShown("import"), "trying again takes the old error away");
        _answer.SetResult(new(HttpStatusCode.NotFound));
        await import;
        Check.True(w.Notices.IsShown("import"), "the new one");
        File.Delete(ErrorLog.FilePath); // both are in it, as they should be
    });

    // ---- every-window-3

    [Test] static Task WhatHappenedIsSaid() => Run("{}", r => r.BeforeStart += () => Preset("Mine", 3), async r =>
    {
        var said = new List<string>();
        Speech.Said += said.Add;
        try
        {
            await r.Connected();
            var w = r.Window;
            Check.True(said.Contains("Connected"), "connected: " + string.Join(" / ", said));
            async Task Said(string what, Action act, Func<TextBlock> where)
            {
                await Ui.Idle(200);
                said.Clear();
                act();
                await Check.Eventually(() => where().Text is { Length: > 0 } t && said.Contains(t), $"{what}: \"{where().Text}\" is on the screen, said: {string.Join(" / ", said)}");
                Check.True(AutomationProperties.GetLiveSetting(where()) != AutomationLiveSetting.Off, what + " is marked as live");
            }
            await Said("shared", () => Click(w.ShareBtn), () => w.ApplyStatus);
            await Said("shared again", () => Click(w.ShareBtn), () => w.ApplyStatus);
            Answer(Type("Saved one"));
            await Said("saved", () => Click(w.SaveBtn), () => w.ApplyStatus);
            await Task.Delay(500);
            said.Clear();
            for (int i = 0; i < 4; i++) { w.SetBand(4, i); await Task.Delay(200); }
            await Check.Eventually(() => w.ApplyStatus.Text == "Applied", "applied");
            Check.Equal("", string.Join(" / ", said), "a slider says nothing by itself");
            w.ShowPage(w.TabMic);
            await Said("microphone", () => w.PageMic.OnCheck.IsChecked = true, () => w.PageMic.StateText);
            var s = r.Station!;
            r.Station = null;
            await Said("unplugged", s.Unplug, () => w.ConnText);
            Check.Equal(1, said.Count(x => x == w.ConnText.Text), "once");
        }
        finally { Speech.Said -= said.Add; }
    });

    // ---- every-window-11

    [Test] static Task CardsHaveHeadingsAndSlidersSayWhatTheyMean() => Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var w = r.Window;
        static IEnumerable<TextBlock> Texts(DependencyObject o)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is TextBlock t) yield return t;
                foreach (var x in Texts(c)) yield return x;
            }
        }
        foreach (var (tab, some) in new[] { (w.TabHeadset, "Equalizer|Custom EQ (on base station)"), (w.TabMix, "Game and chat"), (w.TabGames, "A sound for each game"), (w.TabMic, "Hear yourself"), (w.TabSettings, "Windows volume") })
        {
            w.ShowPage(tab);
            await Ui.Idle(200);
            var headings = Texts(w).Where(t => t.IsVisible && AutomationProperties.GetHeadingLevel(t) == AutomationHeadingLevel.Level2).Select(t => t.Text).ToList();
            Check.True(headings.Any(some.Split('|').Contains), $"{tab.Content}: {string.Join(", ", headings)}");
        }
        w.AutoOffSlider.Value = 5;
        Check.True(w.AutoOffValue.Text.Contains("min") && UIElementAutomationPeer.CreatePeerForElement(w.AutoOffSlider).GetHelpText() == w.AutoOffValue.Text, "not just 5");
    });

    // ---- every-window-14

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int what, out int value, int size);

    [Test] static Task EveryWindowHasADarkTitleBar() => Ui.Run(async () =>
    {
        Window[] All() =>
        [
            new AskDialog("a", "b", "", "OK", null), new ConfirmDialog("a", "b", "Yes"), new ImportDialog(""), new TextWindow("a", "b"), new GamePicker([]),
            new BlindWindow([new("A", new double[10], "a"), new("B", new double[10], null)], 0, 1, _ => Task.FromResult(true), () => new Sound.SilentPlayer(), TimeSpan.FromMilliseconds(5)),
        ];
        try
        {
            foreach (var colors in new Theme.ContrastColors?[] { null, Shots.NightSky })
            {
                Theme.Force(colors);
                foreach (var w in All())
                {
                    Ui.ShowOffScreen(w);
                    await Ui.Idle();
                    DwmGetWindowAttribute(new WindowInteropHelper(w).Handle, 20, out int dark, 4);
                    w.Close();
                    Check.Equal(colors == null ? 1 : 0, dark, w.GetType().Name);
                }
            }
        }
        finally { Theme.Force(null); }
    });
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BaseDeck.Device;
using BaseDeck.Games;
using BaseDeck.Presets;

namespace BaseDeck.UI;

/// <summary>Profiles per game: the list. Changes are written into the profiles and reported; MainWindow does the rest.</summary>
public partial class GamesPage : UserControl
{
    internal static readonly string[] SidetoneNames = ["Off", "Low", "Medium", "High"];
    private const string Leave = "Don't change";

    /// <summary>One line of a list to choose from. A heading can't be chosen.</summary>
    private sealed record Choice(object? Key, string Name, bool Heading = false)
    {
        public override string ToString() => Name;
    }

    private sealed record Row(GameProfile Game, FrameworkElement Element, TextBlock Note, ComboBox Eq, bool PresetGone);

    private readonly List<Row> _rows = new();
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private GameProfile? _playing;

    internal Func<string, ImageSource?> IconOf { get; set; } = _ => null;
    /// <summary>Then nobody needs to be told that BaseDeck has to be running.</summary>
    internal bool StartsWithWindows { set => RunningText.Visibility = value ? Visibility.Collapsed : Visibility.Visible; }
    internal event Action? PickRequested;
    internal event Action? BrowseRequested;
    internal event Action<GameProfile>? Edited;
    internal event Action<GameProfile>? RemoveRequested;

    public GamesPage()
    {
        InitializeComponent();
        SetColumns(Headings);
        string[] names = ["", "Game", "EQ", "Noise control", "Sidetone", "On", ""];
        for (int i = 0; i < names.Length; i++)
            if (names[i].Length > 0) Headings.Children.Add(At(i, new TextBlock { Text = names[i], Style = (Style)FindResource("Caption"), Margin = new Thickness(i == 1 ? 10 : 0, 0, 0, 0) }));
    }

    private static void SetColumns(Grid g)
    {
        foreach (var width in new[] { new GridLength(36), new GridLength(1, GridUnitType.Star), new GridLength(196), new GridLength(146), new GridLength(136), new GridLength(38), GridLength.Auto })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        g.ColumnDefinitions[1].MinWidth = 180;
        g.ColumnDefinitions[^1].MinWidth = 34;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || Math.Abs(HeadingsScroll.HorizontalOffset - e.HorizontalOffset) > 0.5)
            HeadingsScroll.ScrollToHorizontalOffset(e.HorizontalOffset);
    }

    private static T At<T>(int column, T e) where T : UIElement { Grid.SetColumn(e, column); return e; }

    private void OnPick(object sender, RoutedEventArgs e) => PickRequested?.Invoke();
    private void OnBrowse(object sender, RoutedEventArgs e) => BrowseRequested?.Invoke();

    internal void ShowGames(IReadOnlyList<GameProfile> games, IReadOnlyList<EqPreset> presets)
    {
        var listVisibility = games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HeadingsScroll.Visibility = Scroll.Visibility = Headings.Visibility = listVisibility;
        Empty.Visibility = games.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (games.Count == 0) Scroll.ScrollToHorizontalOffset(0);
        _rows.Clear();
        Rows.Children.Clear();
        var sounds = Sounds(presets);
        foreach (var g in games)
        {
            var row = Build(g, sounds, presets);
            _rows.Add(row);
            Rows.Children.Add(row.Element);
        }
        ShowPlaying(_playing);
    }

    private static List<Choice> Sounds(IReadOnlyList<EqPreset> presets)
    {
        var list = new List<Choice> { new(null, Leave) };
        void Group(string heading, IEnumerable<Choice> items)
        {
            var all = items.ToList();
            if (all.Count == 0) return;
            list.Add(new(null, heading, Heading: true));
            list.AddRange(all);
        }
        Group("Favorites", presets.Where(p => p.IsFavorite).Select(p => new Choice(p.Key, p.Name)));
        foreach (var category in presets.Where(p => !p.IsFavorite).GroupBy(p => p.Category)) Group(category.Key, category.Select(p => new Choice(p.Key, p.Name)));
        Group("In the base station", GameSound.StationNames.Select((name, slot) => new Choice(GameSound.StationKey(slot), name)));
        return list;
    }

    private Row Build(GameProfile g, List<Choice> sounds, IReadOnlyList<EqPreset> presets)
    {
        var grid = new Grid { Margin = new Thickness(0, 7, 0, 7) };
        SetColumns(grid);
        var tile = Tile(g.Name, null);
        _ = LoadIcon(tile, g.Path);
        grid.Children.Add(tile);

        // Looks like text at rest, with an edit icon and hover outline to show it can be renamed inline.
        var name = new TextBox { Text = g.Name, Style = RenameBoxStyle, Padding = new Thickness(4, 2, 4, 2), MaxLength = 80, ToolTip = "Click to rename", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(name, "Name of the game");
        var editCue = new TextBlock
        {
            Text = "\uE70F",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 11,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            IsHitTestVisible = false,
        };
        editCue.Use(TextBlock.ForegroundProperty, "Dim");
        name.GotKeyboardFocus += (_, _) => editCue.Visibility = Visibility.Collapsed;
        name.LostKeyboardFocus += (_, _) =>
        {
            editCue.Visibility = Visibility.Visible;
            var text = name.Text.Trim();
            if (text.Length == 0) { name.Text = g.Name; return; }
            if (text == g.Name) return;
            g.Name = text;
            NameControls(grid, text);
            Edited?.Invoke(g);
        };
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) name.Text = g.Name;
            else if (e.Key != Key.Enter) return;
            e.Handled = true;
            name.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        nameRow.Children.Add(name);
        nameRow.Children.Add(editCue);
        var note = new TextBlock { Style = (Style)FindResource("Caption"), Margin = new Thickness(9, 0, 7, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var about = At(1, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 8, 0) });
        about.Children.Add(nameRow);
        about.Children.Add(note);
        grid.Children.Add(about);

        bool gone = g.Preset != null && GameSound.Of(g, presets) == null;
        var mine = sounds;
        if (g.Preset != null && !sounds.Any(c => g.Preset.Equals(c.Key)))
            mine = [new(g.Preset, gone ? g.Preset.Split('|')[^1] + " (gone)" : GameSound.Of(g, presets)!.Value.Name), .. sounds];
        var eq = Combo(2, "EQ", mine, g.Preset, key =>
        {
            if (key is string k && presets.FirstOrDefault(p => p.Key == k) is { } p) g.Use(p);
            else (g.Preset, g.PresetFile) = (key as string, null);
            ShowNote(g);
        });
        var noise = Combo(3, "Noise control", [new(null, Leave), new(NoiseMode.Off, "Off"), new(NoiseMode.Transparency, "Transparency"), new(NoiseMode.Anc, "Noise cancelling")], g.Noise, key => g.Noise = key as NoiseMode?);
        var sidetone = Combo(4, "Sidetone", [new(null, Leave), .. SidetoneNames.Select((n, i) => new Choice(i, n))], g.Sidetone, key => g.Sidetone = key as int?);
        eq.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("SelectedItem.Name") { Source = eq }); // the name of a preset can be longer than the list is wide
        foreach (var c in new[] { eq, noise, sidetone }) grid.Children.Add(c);

        var on = At(5, new CheckBox { IsChecked = g.On, VerticalAlignment = VerticalAlignment.Center, Tag = "Use the profile", ToolTip = "Use this profile" });
        on.Click += (_, _) => { g.On = on.IsChecked == true; ShowNote(g); Edited?.Invoke(g); };
        grid.Children.Add(on);

        var remove = At(6, new Button { Padding = new Thickness(8, 5, 8, 5), MinWidth = 32, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center, Tag = "Remove", ToolTip = "Remove from the list" });
        remove.Content = new TextBlock { Text = "\uE74D", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 };
        remove.Click += (_, _) => RemoveRequested?.Invoke(g);
        grid.Children.Add(remove);
        NameControls(grid, g.Name);

        var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = grid };
        line.Use(Border.BorderBrushProperty, "Line");
        return new(g, line, note, eq, gone);

        ComboBox Combo(int column, string what, IReadOnlyList<Choice> choices, object? chosen, Action<object?> set)
        {
            var c = At(column, new ComboBox
            {
                ItemsSource = choices, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Tag = what,
                ItemContainerStyle = ItemStyle, SelectedItem = choices.FirstOrDefault(x => !x.Heading && Equals(x.Key, chosen)) ?? choices[0],
            });
            c.SelectionChanged += (_, _) =>
            {
                if (c.SelectedItem is not Choice { Heading: false } to) return;
                set(to.Key);
                Edited?.Invoke(g);
            };
            return c;
        }
    }

    /// <summary>For screen readers: "EQ for Halo".</summary>
    private static void NameControls(Grid row, string game)
    {
        foreach (var c in row.Children.OfType<Control>())
            if (c.Tag is string what) AutomationProperties.SetName(c, $"{what} for {game}".Replace("Remove for", "Remove"));
    }

    private Style? _renameBoxStyle;
    private Style RenameBoxStyle
    {
        get
        {
            if (_renameBoxStyle != null) return _renameBoxStyle;
            _renameBoxStyle = new Style(typeof(TextBox), (Style)FindResource(typeof(TextBox)));
            _renameBoxStyle.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
            _renameBoxStyle.Setters.Add(new Setter(CursorProperty, Cursors.IBeam));
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("PanelHi")));
            _renameBoxStyle.Triggers.Add(hover);
            var focused = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
            focused.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("PanelHi")));
            _renameBoxStyle.Triggers.Add(focused);
            return _renameBoxStyle;
        }
    }

    private Style? _itemStyle;
    private Style ItemStyle
    {
        get
        {
            if (_itemStyle != null) return _itemStyle;
            _itemStyle = new Style(typeof(ComboBoxItem), (Style)FindResource(typeof(ComboBoxItem)));
            var heading = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Choice.Heading)), Value = true };
            heading.Setters.Add(new Setter(IsEnabledProperty, false));
            heading.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("Dim")));
            heading.Setters.Add(new Setter(FontSizeProperty, 11.5));
            heading.Setters.Add(new Setter(MarginProperty, new Thickness(0, 6, 0, 0)));
            _itemStyle.Triggers.Add(heading);
            return _itemStyle;
        }
    }

    /// <summary>The program's icon, or its first letter while there is none.</summary>
    internal static Grid Tile(string name, ImageSource? icon)
    {
        var tile = new Grid { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        if (icon != null)
        {
            tile.Children.Add(new Image { Source = icon, Width = 28, Height = 28 });
            return tile;
        }
        var letter = new TextBlock { Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?", FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        letter.Use(TextBlock.ForegroundProperty, "Dim");
        var back = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = letter };
        back.Use(Border.BackgroundProperty, "PanelHi");
        back.Use(Border.BorderBrushProperty, "Edge");
        tile.Children.Add(back);
        return tile;
    }

    private async Task LoadIcon(Grid tile, string path)
    {
        if (!_icons.TryGetValue(path, out var icon))
        {
            var load = IconOf;
            icon = _icons[path] = await Task.Run(() => load(path));
        }
        if (icon == null) return;
        tile.Children.Clear();
        tile.Children.Add(new Image { Source = icon, Width = 28, Height = 28 });
    }

    internal void ShowPlaying(GameProfile? playing)
    {
        _playing = playing;
        foreach (var r in _rows) ShowNote(r.Game);
    }

    private void ShowNote(GameProfile g)
    {
        if (_rows.FirstOrDefault(r => r.Game == g) is not { } row) return;
        bool gone = row.PresetGone && row.Eq.SelectedIndex == 0;
        (string text, string brush) = gone ? ("Its preset is gone: choose another", "Warn")
            : !g.On ? ("Switched off", "Dim")
            : g == _playing ? ("Playing now", "Good")
            : g is { Preset: null, Noise: null, Sidetone: null } ? ("Nothing chosen for it yet", "Warn")
            : (g.Exe, "Dim");
        row.Note.Text = text;
        row.Note.ToolTip = g.Path.Length > 0 ? g.Path : null;
        row.Note.Use(TextBlock.ForegroundProperty, brush);
    }

    /// <summary>Go to a game's row, ready to choose its sound.</summary>
    internal void Focus(GameProfile g)
    {
        if (_rows.FirstOrDefault(r => r.Game == g) is not { } row) return;
        UpdateLayout();
        row.Element.BringIntoView();
        row.Eq.Focus();
    }

    // For the tests.
    internal ComboBox EqBox(GameProfile g) => _rows.First(r => r.Game == g).Eq;
    internal string NoteOf(GameProfile g) => _rows.First(r => r.Game == g).Note.Text;
    internal int Count => _rows.Count;
}

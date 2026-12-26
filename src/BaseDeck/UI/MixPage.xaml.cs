using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BaseDeck.Audio;

namespace BaseDeck.UI;

/// <summary>Where the headset stands among Windows' outputs.</summary>
internal enum MixOutput { None, NotDefault, Default }

/// <summary>Game/chat mix. Shows what it is told and says what the user does; MainWindow.Mix.cs does it.</summary>
public partial class MixPage : UserControl
{
    private bool _setting;
    private readonly Dictionary<string, MixRow> _rows = [];

    internal event Action<int>? Moved;
    internal event Action<string, MixSide>? SideChosen;
    internal event Action<string, float>? LevelChosen;
    internal event Action? PutBack;
    internal event Action<bool>? DialChosen;
    internal event Action? DialRetryRequested;
    internal event Action? SoundSettings;

    public MixPage()
    {
        InitializeComponent();
        ShowPosition(0);
    }

    internal void ShowPosition(int position)
    {
        _setting = true;
        Mix.Value = position;
        _setting = false;
        GameValue.Text = $"{MixCore.Level(position, MixSide.Game)}%";
        ChatValue.Text = $"{MixCore.Level(position, MixSide.Chat)}%";
    }

    internal void ShowDial(bool on, bool canChange, string? status, bool canRetry = false)
    {
        _setting = true;
        DialCheck.IsChecked = on;
        _setting = false;
        DialCheck.IsEnabled = canChange;
        DialStatus.Visibility = status == null ? Visibility.Collapsed : Visibility.Visible;
        DialStatus.Say(status ?? "");
        DialRetryBtn.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="state">Null: nothing is known yet.</param>
    internal void Show(MixState? state, MixOutput output)
    {
        var apps = output == MixOutput.None ? [] : state?.Apps ?? [];
        PutBackBtn.Switch(state?.CanPutBack == true, Mix);
        ShowRows(apps);

        string? note = output switch
        {
            MixOutput.None => "Windows doesn't list the headset as a sound output. Connect the base station, or check in Windows' sound settings that the headset is allowed.",
            _ when state?.Reachable == false => "Windows' sound service doesn't answer. BaseDeck keeps trying.",
            MixOutput.NotDefault when apps.Count == 0 => "Windows is playing through another output, so there is nothing to mix. Choose the headset as the output.",
            MixOutput.NotDefault => "Windows is playing through another output. Only programs that were sent to the headset are listed here.",
            _ when state != null && apps.Count == 0 => "Nothing is playing yet. Start a game, a call or some music, and it appears here.",
            _ => null,
        };
        OutputNote.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        OutputText.Say(note ?? "");
        SoundSettingsBtn.Visibility = output == MixOutput.Default ? Visibility.Collapsed : Visibility.Visible;

        // With another output as Windows' choice, the advice above comes first: chat programs usually follow it.
        var elsewhere = output != MixOutput.Default ? [] : state?.Elsewhere ?? [];
        ElsewhereText.Text = string.Join("\n", elsewhere.Select(e => $"{e.Name} plays to {e.Output}, where the mix doesn't reach it. Choose the headset as the output in {e.Name}'s own settings."));
        ElsewhereText.Visibility = elsewhere.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var closed = output == MixOutput.None ? [] : state?.Closed ?? [];
        ClosedText.Text = closed.Count == 0 ? "" : $"Closed while turned down: {string.Join(", ", closed.Take(5))}{(closed.Count > 5 ? $" and {closed.Count - 5} more" : "")}. " +
            "They get their own volume back the next time they play, if BaseDeck is running then.";
        ClosedText.Visibility = closed.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowRows(IReadOnlyList<MixApp> apps)
    {
        foreach (var gone in _rows.Keys.Except(apps.Select(a => a.Key)).ToList())
        {
            Rows.Children.Remove(_rows[gone]);
            _rows.Remove(gone);
        }
        foreach (var a in apps)
        {
            if (!_rows.TryGetValue(a.Key, out var row))
            {
                _rows[a.Key] = row = new MixRow(a.Key, (Style)FindResource("Seg"), (Style)FindResource("Caption"));
                row.SideChosen += s => SideChosen?.Invoke(a.Key, s);
                row.LevelChosen += v => LevelChosen?.Invoke(a.Key, v);
                Rows.Children.Add(row);
            }
            row.Show(a);
        }
        // The order follows what plays, but never moves a row away from under the mouse or the keyboard.
        if (Rows.IsKeyboardFocusWithin || Rows.IsMouseOver) return;
        for (int i = 0; i < apps.Count; i++)
        {
            var row = _rows[apps[i].Key];
            if (Rows.Children[i] == row) continue;
            Rows.Children.Remove(row);
            Rows.Children.Insert(i, row);
        }
    }

    internal MixRow? Row(string key) => _rows.GetValueOrDefault(key);

    private void OnMix(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_setting || !IsInitialized) return;
        int position = MixCore.Snap(e.NewValue);
        ShowPosition(position);
        Moved?.Invoke(position);
    }

    private void Centre() { ShowPosition(0); Moved?.Invoke(0); }
    private void OnCentre(object sender, RoutedEventArgs e) => Centre();
    private void OnMixDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => CentreAndLetGo();
    /// <summary>The second click also takes hold of the slider's knob, and the slightest movement would pull it back to the mouse.</summary>
    internal void CentreAndLetGo()
    {
        (Mix.Template.FindName("PART_Track", Mix) as System.Windows.Controls.Primitives.Track)?.Thumb?.CancelDrag();
        Centre();
    }
    private void OnPutBack(object sender, RoutedEventArgs e) => PutBack?.Invoke();
    private void OnSoundSettings(object sender, RoutedEventArgs e) => SoundSettings?.Invoke();
    private void OnDialCheck(object sender, RoutedEventArgs e) { if (!_setting) DialChosen?.Invoke(DialCheck.IsChecked == true); }
    private void OnDialRetry(object sender, RoutedEventArgs e) => DialRetryRequested?.Invoke();
}

/// <summary>One program: icon, name, its own volume, and its side.</summary>
internal sealed class MixRow : Border
{
    private readonly Image _icon = new() { Width = 28, Height = 28 };
    private readonly TextBlock _letter = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detail, _value;
    private bool _setting;

    internal readonly Slider Level = new() { Minimum = 0, Maximum = 100, SmallChange = 2, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
    internal readonly RadioButton Game = new() { Content = "Game" }, Chat = new() { Content = "Chat" }, Off = new() { Content = "Leave alone" };
    internal string Title => _name.Text;
    internal string Detail => _detail.Text;

    public event Action<MixSide>? SideChosen;
    public event Action<float>? LevelChosen;

    public MixRow(string key, Style seg, Style caption)
    {
        Padding = new(0, 8, 0, 8);
        var g = new Grid();
        foreach (var width in new[] { new GridLength(40), new GridLength(1, GridUnitType.Star), new GridLength(1.2, GridUnitType.Star), new GridLength(52), new GridLength(236) })
            g.ColumnDefinitions.Add(new() { Width = width });
        void Add(UIElement e, int column) { Grid.SetColumn(e, column); g.Children.Add(e); }

        var tile = new Border { Width = 28, Height = 28, CornerRadius = new(6), HorizontalAlignment = HorizontalAlignment.Left, Child = _letter };
        tile.Use(BackgroundProperty, "PanelHi");
        Add(tile, 0);
        _icon.HorizontalAlignment = HorizontalAlignment.Left;
        Add(_icon, 0);

        _detail = new() { Style = caption, TextWrapping = TextWrapping.Wrap };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 0) };
        text.Children.Add(_name);
        text.Children.Add(_detail);
        Add(text, 1);

        Add(Level, 2);
        _value = new() { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 14, 0), FontSize = 12.5 };
        Add(_value, 3);

        var sides = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, -4, 0) }; // each button has a gap to the next
        foreach (var (b, side, width) in new[] { (Game, MixSide.Game, 1.0), (Chat, MixSide.Chat, 1.0), (Off, MixSide.Off, 1.5) })
        {
            sides.ColumnDefinitions.Add(new() { Width = new(width, GridUnitType.Star) });
            Grid.SetColumn(b, sides.Children.Count);
            sides.Children.Add(b);
            b.Style = seg;
            b.GroupName = "mix " + key;
            b.Checked += (_, _) => { if (!_setting) SideChosen?.Invoke(side); };
        }
        Off.ToolTip = "The mix doesn't change this program's volume";
        Add(sides, 4);

        Level.ToolTip = "This program's own volume, as in Windows' volume mixer";
        Level.ValueChanged += (_, e) => { _value.Text = $"{e.NewValue:0}%"; if (!_setting) LevelChosen?.Invoke((float)(Math.Round(e.NewValue) / 100)); };
        Child = g;
    }

    public void Show(MixApp a)
    {
        _setting = true;
        if (_name.Text != a.Name)
        {
            _name.Text = a.Name;
            _letter.Text = a.Name[..1].ToUpperInvariant();
            AutomationProperties.SetName(Level, $"{a.Name}: volume");
            AutomationProperties.SetName(Game, $"{a.Name}: game");
            AutomationProperties.SetName(Chat, $"{a.Name}: chat");
            AutomationProperties.SetName(Off, $"{a.Name}: leave alone");
        }
        _name.ToolTip = a.File;
        _icon.Source = a.Icon;
        ((UIElement)_letter.Parent).Visibility = a.Icon == null ? Visibility.Visible : Visibility.Collapsed;
        _detail.Text = a.SetsItsOwn ? "Sets its own volume, so the mix leaves it alone"
            : a.IsMuted ? "Muted in Windows"
            : a.IsPlaying ? MixPrograms.IsBrowser(a.Key) ? "Playing, all tabs together" : "Playing"
            : "Quiet right now";
        _detail.Use(TextBlock.ForegroundProperty, a.SetsItsOwn || a.IsMuted ? "Warn" : a.IsPlaying ? "Good" : "Dim");
        // Windows' level isn't always a whole percent: showing it must not become a change.
        if (!Level.IsMouseCaptureWithin) { Level.Value = a.Percent; _value.Text = $"{a.Percent}%"; }
        (a.Side switch { MixSide.Game => Game, MixSide.Chat => Chat, _ => Off }).IsChecked = true;
        _setting = false;
    }
}

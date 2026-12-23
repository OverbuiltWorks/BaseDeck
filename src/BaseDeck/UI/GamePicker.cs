using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BaseDeck.Games;

namespace BaseDeck.UI;

/// <summary>"Add the game I'm playing": the programs that have a window right now.</summary>
internal sealed class GamePicker : Window
{
    internal sealed record Item(RunningProgram Program, string Name, ImageSource? Icon);

    internal readonly ListBox List = new() { MaxHeight = 330, Margin = new Thickness(0, 10, 0, 14) };
    internal readonly Button Ok;
    internal Item? Chosen => (List.SelectedItem as ListBoxItem)?.Tag as Item;

    public GamePicker(IReadOnlyList<Item> items)
    {
        Title = "Add a game";
        SizeToContent = SizeToContent.Height;
        Width = 460;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Panel");
        this.Use(ForegroundProperty, "Fg");
        this.OwnTitleBar();
        AutomationProperties.SetName(List, "Open programs");
        foreach (var i in items) List.Items.Add(Row(i));

        Ok = new Button { Content = "Add", Style = (Style)Application.Current.Resources["Primary"], IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        Ok.Click += (_, _) => DialogResult = true;
        List.SelectionChanged += (_, _) => Ok.IsEnabled = Chosen != null;
        List.MouseDoubleClick += (_, e) => { if (Chosen != null && ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) != null) DialogResult = true; };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Which one is it?", Style = (Style)FindResource("CardTitle"), Margin = default });
        var hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            Text = items.Count > 0 ? "These are open right now, usually the last used first. If your game isn't here, start it and come back with Alt+Tab."
                : "No other program is open. Start the game, wait until you see its window, and come back with Alt+Tab.",
        };
        hint.Use(TextBlock.ForegroundProperty, "Dim");
        panel.Children.Add(hint);
        if (items.Count > 0) panel.Children.Add(List); else hint.Margin = new Thickness(0, 4, 0, 14);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) =>
        {
            if (List.Items.Count == 0) return;
            List.SelectedIndex = 0;
            (List.Items[0] as ListBoxItem)?.Focus();
        };
    }

    private static ListBoxItem Row(Item i)
    {
        var row = new DockPanel();
        var icon = GamesPage.Tile(i.Name, i.Icon);
        icon.Margin = new Thickness(0, 0, 11, 0);
        row.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = i.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        // Which of two similar ones it is. Drawn in the row's own colour, so it can be read on a chosen row too.
        text.Children.Add(new TextBlock { Text = i.Program.Title.Length > 0 && i.Program.Title != i.Name ? $"{i.Program.Exe} · {i.Program.Title}" : i.Program.Exe, FontSize = 11.5, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        var item = new ListBoxItem { Content = row, Tag = i };
        AutomationProperties.SetName(item, i.Name);
        return item;
    }
}

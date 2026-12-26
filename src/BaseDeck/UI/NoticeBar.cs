using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace BaseDeck.UI;

public enum NoticeKind { Info, Warning, Error }

/// <summary>
/// Messages above the panels: what is going on, in plain words, with what can be done about it.
/// Each has a key, so showing it again replaces it and it can be taken away when the matter is settled.
/// </summary>
public sealed class NoticeBar : StackPanel
{
    private readonly Dictionary<string, (NoticeKind Kind, string Text, string ButtonSig, FrameworkElement Element)> _shown = new();

    public bool IsShown(string key) => _shown.ContainsKey(key);
    public string? TextOf(string key) => _shown.TryGetValue(key, out var n) ? n.Text : null;

    public void Show(string key, NoticeKind kind, string text, params (string Label, Action Action)[] buttons)
    {
        string buttonSig = string.Join("\0", buttons.Select(b => b.Label));
        if (_shown.TryGetValue(key, out var old) && old.Kind == kind && old.Text == text && old.ButtonSig == buttonSig) return;
        bool focused = old.Element?.IsKeyboardFocusWithin == true;
        TakeAway(key);

        var (glyph, brush) = kind switch
        {
            NoticeKind.Error => ("\uE783", "Bad"),
            NoticeKind.Warning => ("\uE7BA", "Warn"),
            _ => ("\uE946", "Accent"),
        };
        var row = new DockPanel { LastChildFill = true };
        var icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.Use(TextBlock.ForegroundProperty, brush);
        AutomationProperties.SetName(icon, kind.ToString());
        row.Children.Add(icon);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 380, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(actions, Dock.Right);
        foreach (var (label, action) in buttons)
        {
            var b = new Button { Content = label, Margin = new Thickness(8, 2, 0, 2) };
            if (actions.Children.Count == 0 && buttons.Length > 1) b.Style = (Style)FindResource("Primary");
            else b.Use(Control.BackgroundProperty, "Subtle");
            b.Click += (_, _) => action();
            actions.Children.Add(b);
        }
        row.Children.Add(actions);
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(message, kind == NoticeKind.Info ? AutomationLiveSetting.Polite : AutomationLiveSetting.Assertive);
        row.Children.Add(message);

        var card = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 9, 10, 9), Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(3, 0, 0, 0), Child = row,
        };
        card.Use(Border.BackgroundProperty, "PanelHi");
        card.Use(Border.BorderBrushProperty, brush);
        _shown[key] = (kind, text, buttonSig, card);
        Children.Add(card);
        card.Loaded += (_, _) =>
        {
            card.BringIntoView(); // with several messages the newest can be out of sight
            message.SayAgain();
        };
        if (focused) KeepFocus(card);
    }

    public void Remove(string key)
    {
        if (!_shown.TryGetValue(key, out var n)) return;
        bool focused = n.Element.IsKeyboardFocusWithin;
        TakeAway(key);
        if (focused) KeepFocus(Children.OfType<FrameworkElement>().FirstOrDefault(c => ButtonIn(c) != null));
    }

    private void TakeAway(string key)
    {
        if (_shown.Remove(key, out var n)) Children.Remove(n.Element);
    }

    /// <summary>The message with the keyboard focus has gone and there is no other with a button.</summary>
    internal event Action? FocusLost;

    /// <summary>Whoever answers a message with the keyboard goes on from here, not from the top of the window.</summary>
    private void KeepFocus(FrameworkElement? card)
    {
        if (card != null) UpdateLayout(); // a new one can't have the focus before
        if (card == null || ButtonIn(card)?.Focus() != true) FocusLost?.Invoke();
    }

    private static Button? ButtonIn(FrameworkElement card) =>
        ((card as Border)?.Child as Panel)?.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>()).FirstOrDefault();
}

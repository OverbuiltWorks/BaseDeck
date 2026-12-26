using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace BaseDeck.UI;

/// <summary>The app's own small dialogs: one line of text, or a question before something that can't be undone.</summary>
internal static class Prompt
{
    /// <summary>For the tests, which keep dialogs off the screen.</summary>
    internal static Func<Window, bool?> Show = w => w.ShowDialog();

    /// <param name="wrong">Says why a text can't be used, or null when it can.</param>
    public static string? Ask(Window owner, string title, string label, string initial = "", string ok = "OK", Func<string, string?>? wrong = null)
    {
        var d = new AskDialog(title, label, initial, ok, wrong) { Owner = owner };
        return Show(d) == true ? d.Answer : null;
    }

    /// <param name="yes">What will be done, on the button: "Delete".</param>
    public static bool Confirm(Window owner, string title, string question, string yes) =>
        Show(new ConfirmDialog(title, question, yes) { Owner = owner }) == true;

    /// <summary>Dark-themed standalone info/warning dialog (safe fallback to MessageBox if WPF is not ready).</summary>
    public static void Info(string message, string title = "BaseDeck", bool warning = false)
    {
        if (Application.Current == null)
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, warning ? MessageBoxImage.Warning : MessageBoxImage.Information);
            return;
        }
        ShowStandalone(() => new MessageDialog(title, message, "OK", cancelLabel: null, primaryDefault: true, warning: warning));
    }

    /// <summary>Dark-themed standalone confirmation dialog (Enter/Esc cancels safely).</summary>
    public static bool AskConfirm(string message, string title = "BaseDeck", string okLabel = "OK", string cancelLabel = "Cancel")
    {
        if (Application.Current == null)
            return MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        return ShowStandalone(() => new MessageDialog(title, message, okLabel, cancelLabel, primaryDefault: false, warning: false)) == true;
    }

    /// <summary>Shows a dialog before MainWindow exists without letting WPF assign it as MainWindow and shut down the app on close.</summary>
    private static bool? ShowStandalone(Func<Window> create)
    {
        var app = Application.Current;
        bool hadMain = app?.MainWindow != null;
        var prevMode = app?.ShutdownMode ?? ShutdownMode.OnExplicitShutdown;
        bool guard = app != null && !hadMain && prevMode != ShutdownMode.OnExplicitShutdown;
        if (guard) app!.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Window? d = null;
        try
        {
            d = create();
            return Show(d);
        }
        finally
        {
            if (app != null && !hadMain && ReferenceEquals(app.MainWindow, d)) app.MainWindow = null;
            if (guard) app!.ShutdownMode = prevMode;
        }
    }

    /// <summary>What the two have in common. The first button is the one that does something.</summary>
    internal static void Build(Window w, string title, Button does, Button cancel, params UIElement[] content)
    {
        w.Title = title;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.ResizeMode = ResizeMode.NoResize;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.ShowInTaskbar = false;
        w.UseLayoutRounding = true;
        w.Use(Control.BackgroundProperty, "Panel");
        w.Use(Control.ForegroundProperty, "Fg");
        w.OwnTitleBar();
        does.MinWidth = cancel.MinWidth = 80;
        does.Margin = new Thickness(0, 0, 8, 0);
        does.Click += (_, _) => w.DialogResult = true;
        cancel.Content = "Cancel";
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(does);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(18) };
        foreach (var e in content) panel.Children.Add(e);
        panel.Children.Add(buttons);
        w.Content = panel;
    }
}

/// <summary>One line of text. It can't be left empty.</summary>
internal sealed class AskDialog : Window
{
    internal readonly TextBox Box = new() { Margin = new Thickness(0, 8, 0, 0), Width = 380, MaxLength = 60 };
    internal readonly TextBlock Note = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    internal readonly Button Ok = new() { IsDefault = true }, No = new();
    internal string Answer => Box.Text.Trim();

    public AskDialog(string title, string label, string initial, string ok, Func<string, string?>? wrong)
    {
        Ok.Content = ok;
        Ok.Style = (Style)FindResource("Primary");
        Box.Text = initial;
        AutomationProperties.SetName(Box, label.TrimEnd(':'));
        AutomationProperties.SetLiveSetting(Note, AutomationLiveSetting.Polite);
        Note.Use(TextBlock.ForegroundProperty, "Warn");
        Prompt.Build(this, title, Ok, No, new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left }, Box, Note);
        void Look()
        {
            string? why = Answer.Length > 0 ? wrong?.Invoke(Answer) : null;
            Ok.IsEnabled = Answer.Length > 0 && why == null;
            Note.Visibility = why != null ? Visibility.Visible : Visibility.Collapsed;
            Note.Say(why ?? "");
        }
        Look();
        Box.TextChanged += (_, _) => Look();
        Loaded += (_, _) => { Box.Focus(); Box.SelectAll(); };
    }
}

/// <summary>A question. Enter, Esc and the X all leave things as they are.</summary>
internal sealed class ConfirmDialog : Window
{
    internal readonly Button Yes = new(), No = new() { IsDefault = true };

    public ConfirmDialog(string title, string question, string yes)
    {
        Yes.Content = yes;
        // A screen reader reads the button that has the focus, so the question goes with it.
        AutomationProperties.SetHelpText(No, question);
        Prompt.Build(this, title, Yes, No, new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, MinWidth = 240 });
        Loaded += (_, _) => No.Focus();
    }
}

/// <summary>Standalone dark-themed message or confirmation window for installer/startup prompts.</summary>
internal sealed class MessageDialog : Window
{
    internal readonly Button Ok = new();
    internal readonly Button? Cancel;

    public MessageDialog(string title, string message, string okLabel, string? cancelLabel, bool primaryDefault, bool warning)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        UseLayoutRounding = true;
        this.Use(BackgroundProperty, "Panel");
        this.Use(ForegroundProperty, "Fg");
        this.OwnTitleBar();

        Ok.Content = okLabel;
        Ok.MinWidth = 84;
        Ok.IsDefault = primaryDefault;
        Ok.IsCancel = cancelLabel == null;
        if (primaryDefault) Ok.Style = (Style)FindResource("Primary");
        Ok.Click += (_, _) => DialogResult = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(Ok);
        if (cancelLabel != null)
        {
            Ok.Margin = new Thickness(0, 0, 8, 0);
            Cancel = new Button { Content = cancelLabel, MinWidth = 84, IsDefault = !primaryDefault, IsCancel = true };
            AutomationProperties.SetHelpText(Cancel, message);
            buttons.Children.Add(Cancel);
        }

        var row = new DockPanel();
        if (warning)
        {
            var icon = new TextBlock
            {
                Text = "\uE7BA",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 18,
                Margin = new Thickness(0, 1, 12, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            icon.Use(TextBlock.ForegroundProperty, "Warn");
            AutomationProperties.SetName(icon, "Warning");
            row.Children.Add(icon);
        }
        row.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440, MinWidth = 260 });

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(row);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => (Cancel ?? Ok).Focus();
    }
}

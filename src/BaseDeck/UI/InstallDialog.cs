using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BaseDeck.Install;

namespace BaseDeck.UI;

/// <summary>What the installer asks: where to, and which shortcuts. It starts with what is already there, or the usual.</summary>
internal sealed class InstallDialog : Window
{
    internal readonly CheckBox Desktop = new() { Content = "Desktop shortcut" };
    internal readonly CheckBox StartMenu = new() { Content = "Start menu shortcut", Margin = new(0, 8, 0, 0) };
    internal readonly CheckBox WithWindows = new() { Content = "Start with Windows, in the tray", Margin = new(0, 8, 0, 0) };
    internal readonly CheckBox Launch = new() { Content = "Launch BaseDeck when finished", Margin = new(0, 8, 0, 0) };
    internal readonly TextBox Folder = new() { IsReadOnly = true, IsReadOnlyCaretVisible = true };
    internal readonly TextBlock Note = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    internal readonly Button Ok = new() { Content = "Install", IsDefault = true }, No = new();
    private readonly SetupPlaces _places;
    private string _programs;

    public SetupChoices Choices => new(_programs, StartMenu.IsChecked == true, Desktop.IsChecked == true, WithWindows.IsChecked == true, Launch.IsChecked == true);

    public InstallDialog(SetupPlaces places, string version)
    {
        _places = places;
        var now = SetupChoices.Now(places);
        _programs = now.Programs;
        (StartMenu.IsChecked, Desktop.IsChecked, WithWindows.IsChecked, Launch.IsChecked) = (now.StartMenu, now.Desktop, now.WithWindows, now.Launch);
        Ok.Style = (Style)FindResource("Primary");
        AutomationProperties.SetName(Folder, "Install in");
        AutomationProperties.SetLiveSetting(Note, AutomationLiveSetting.Polite);
        Note.Use(TextBlock.ForegroundProperty, "Warn");
        var change = new Button { Content = "Change…", Margin = new(8, 0, 0, 0), ToolTip = "Choose another folder" };
        change.Click += (_, _) =>
        {
            var ask = new Microsoft.Win32.OpenFolderDialog { Title = "Install BaseDeck in this folder" };
            if (ask.ShowDialog(this) == true) Choose(ask.FolderName);
        };
        var where = new DockPanel { Margin = new(0, 4, 0, 0) };
        DockPanel.SetDock(change, Dock.Right);
        where.Children.Add(change); where.Children.Add(Folder);
        TextBlock Caption(string text, Thickness margin) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Caption"), Margin = margin };
        var all = new StackPanel { Width = 440 };
        foreach (var e in new UIElement[]
        {
            new TextBlock { Text = "Installs for your Windows account without administrator rights. Existing settings and presets are kept.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) },
            Desktop, StartMenu, WithWindows, Caption("Volume keys and game profiles only work while BaseDeck is running.", new(26, 2, 0, 0)),
            Launch,
            Caption("Install folder", new(0, 14, 0, 0)), where, Note,
        }) all.Children.Add(e);
        Prompt.Build(this, $"Install {AppEnv.Title} {version}", Ok, No, all);
        WindowStartupLocation = WindowStartupLocation.CenterScreen; // there is no other window yet
        ShowInTaskbar = true;
        Show(_places);
        Loaded += (_, _) => Ok.Focus();
    }

    /// <summary>Always a folder of its own: updates and removing work on the whole of it.</summary>
    internal void Choose(string folder)
    {
        var to = _places.In(folder);
        _programs = to.Programs;
        Show(to);
    }

    private void Show(SetupPlaces to)
    {
        Folder.Text = to.Target;
        string? why = Setup.WhyNotIn(to, _places);
        Ok.IsEnabled = why == null;
        Note.Visibility = why != null ? Visibility.Visible : Visibility.Collapsed;
        Note.Say(why ?? "");
    }
}

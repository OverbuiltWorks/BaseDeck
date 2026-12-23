using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BaseDeck.Presets;

namespace BaseDeck.UI;

/// <summary>Paste a preset in any form BaseDeck knows, and see at once what it is.</summary>
internal sealed class ImportDialog : Window
{
    internal readonly TextBox Box = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 10, 0, 8) };
    internal readonly TextBox NameBox = new() { MaxLength = 60, Margin = new(0, 4, 0, 0) };
    private readonly TextBlock _found = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _namePart = new() { Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    internal readonly Button Ok = new() { Content = "Import", IsDefault = true, MinWidth = 84, Margin = new(0, 0, 8, 0), IsEnabled = false };

    public PastedPreset? Result { get; private set; }
    public string PresetName => NameBox.Text.Trim();

    internal readonly Button More = new() { Content = "Find more presets", Margin = new(8, 0, 0, 0), ToolTip = "Opens SteelSeries' page about sharing Sonar presets, with the places where people post them" };
    private const string MoreAt = "https://support.steelseries.com/hc/en-us/articles/31606664478477-How-To-Share-Sonar-Presets";

    /// <param name="openLink">Opens a web page.</param>
    public ImportDialog(string? clipboard, Action<string>? openLink = null)
    {
        Title = "Import a preset";
        Width = 520; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Use(BackgroundProperty, "Panel");
        this.Use(ForegroundProperty, "Fg");
        this.OwnTitleBar();
        Ok.Style = (Style)FindResource("Primary");
        System.Windows.Automation.AutomationProperties.SetName(Box, "Preset to import");
        System.Windows.Automation.AutomationProperties.SetName(NameBox, "Name");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_found, System.Windows.Automation.AutomationLiveSetting.Polite);

        var open = new Button { Content = "Open a file…" };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(Ok); right.Children.Add(cancel);
        var buttons = new Grid { Margin = new(0, 16, 0, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(open); left.Children.Add(More);
        More.Click += (_, _) => openLink?.Invoke(MoreAt);
        buttons.Children.Add(left); buttons.Children.Add(right);
        _namePart.Children.Add(new TextBlock { Text = "Name", Style = (Style)FindResource("Caption") });
        _namePart.Children.Add(NameBox);
        var panel = new StackPanel { Margin = new(18) };
        panel.Children.Add(new TextBlock { Text = "Paste a preset someone shared, a Sonar share link, or an EQ from AutoEq or Equalizer APO.", TextWrapping = TextWrapping.Wrap });
        foreach (UIElement e in new UIElement[] { Box, _found, _namePart, buttons }) panel.Children.Add(e);
        Content = panel;

        Box.TextChanged += (_, _) => Look();
        Ok.Click += (_, _) => DialogResult = true;
        open.Click += (_, _) => OpenFile();
        if (ShareText.Read(clipboard) != null) Box.Text = clipboard!.Trim();
        Look();
        Loaded += (_, _) => { Box.Focus(); Keyboard.Focus(Box); };
    }

    private void Look()
    {
        Result = ShareText.Read(Box.Text);
        _found.Say(Result != null ? "Found: " + Result.What + (Result.Name != null ? $" \"{Result.Name}\"" : "") + (Result.Skipped.Count > 0 ? $" (without {string.Join(", ", Result.Skipped.Distinct())}, which BaseDeck doesn't know)" : "")
            : Box.Text.Trim().Length > 0 ? "No preset found in this text." : "");
        _found.Use(TextBlock.ForegroundProperty, Result != null ? "Good" : "Warn");
        // A Sonar link brings its own name.
        _namePart.Visibility = Result is { Link: null } ? Visibility.Visible : Visibility.Collapsed;
        if (Result is { Link: null }) NameBox.Text = Result.Name ?? "Imported preset";
        else NameBox.Text = "";
        Ok.IsEnabled = Result != null;
    }

    private void OpenFile()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Filter = "Presets (*.json, *.txt)|*.json;*.txt|All files|*.*", Title = "Open a preset" };
        if (pick.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(pick.FileName).Length > 100_000) { Box.Text = ""; _found.Say("That file is too big to be a preset."); return; }
            Box.Text = File.ReadAllText(pick.FileName);
            if (Result is { Link: null, Name: null }) NameBox.Text = Path.GetFileNameWithoutExtension(pick.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); Box.Text = ""; _found.Say("The file couldn't be read: " + e.Message); }
    }

    public static bool CopyText(string text)
    {
        // Another program can be holding the clipboard for a moment.
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, copy: true); return true; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(40); }
        }
        return false;
    }

    public static string? PasteText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }
}

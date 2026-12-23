using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BaseDeck.UI;

/// <summary>The licence and the notices that come with the program.</summary>
internal static class AboutTexts
{
    public static string Licence => Read("LICENSE")!;

    public static string Notices
    {
        get
        {
            var parts = new[] { Read("NOTICES.1"), Read("NOTICES.2") }.OfType<string>().Select(t => t.Trim());
            string text = string.Join("\n\n----------------------------------------------------------------------\n\n", parts);
            // The download that includes .NET carries .NET's own long texts as files.
            string folder = Path.Combine(AppContext.BaseDirectory, "licenses");
            return Directory.Exists(folder) ? $"{text}\n\nThe complete texts for .NET are in {folder}." : text;
        }
    }

    private static string? Read(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        return s == null ? null : new StreamReader(s).ReadToEnd().ReplaceLineEndings("\n");
    }
}

/// <summary>A long text to read, in the app's style. Esc closes it.</summary>
internal sealed class TextWindow : Window
{
    internal readonly TextBox Text;

    public TextWindow(string title, string text)
    {
        Title = title;
        Width = 700; Height = 520; MinWidth = 360; MinHeight = 240;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Use(BackgroundProperty, "Panel");
        this.Use(ForegroundProperty, "Fg");
        this.OwnTitleBar();
        Text = new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Padding = new Thickness(12, 10, 6, 10), VerticalContentAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(Text, title);
        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => Close();
        var panel = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(close, Dock.Bottom);
        panel.Children.Add(close);
        panel.Children.Add(Text);
        Content = panel;
        Loaded += (_, _) => { Text.CaretIndex = 0; Keyboard.Focus(Text); };
    }
}

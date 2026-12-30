using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace BaseDeck.UI;

/// <summary>The first launch: is the headset there, how should it sound, and the two choices that matter every day.</summary>
public partial class WelcomePage : UserControl
{
    public const string AsItIs = "As it is now";

    /// <summary>The presets most people look for, in plain words.</summary>
    internal static readonly (string? Preset, string Label, string Text)[] Choices =
    [
        (null, AsItIs, "Changes nothing"),
        ("Balanced", "Balanced", "Evens out this headset"),
        ("Deep bass", "Deep bass", "Rumble without the boom"),
        ("Footsteps", "Footsteps", "Detail for games"),
        ("Clear voices", "Clear voices", "Calls and podcasts"),
        ("Film", "Film", "Effects and dialogue"),
    ];

    public WelcomePage()
    {
        InitializeComponent();
        ShowOutput(null);
        foreach (var (preset, label, text) in Choices)
        {
            var words = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            words.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            words.Children.Add(new TextBlock { Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
            var b = new RadioButton { Style = (Style)FindResource("Seg"), GroupName = "welcome", Content = words, Tag = preset, Margin = new Thickness(3), IsChecked = preset == null };
            AutomationProperties.SetName(b, label);
            AutomationProperties.SetHelpText(b, text);
            b.Click += (_, _) => Chosen?.Invoke(preset);
            Sounds.Children.Add(b);
        }
    }

    /// <summary>A sound was chosen: the preset's name, or null for the sound the headset came with.</summary>
    internal event Action<string?>? Chosen;

    private bool _canPlay;
    private string? _outputAdvice;

    internal void Show(string glyph, string brush, string title, string text, bool canPlay)
    {
        _canPlay = canPlay;
        StateIcon.Text = glyph;
        StateIcon.Use(TextBlock.ForegroundProperty, brush);
        StateTitle.Say(title);
        StateText.Text = text;
        Sounds.IsEnabled = canPlay;
        Sounds.Opacity = canPlay ? 1 : 0.5;
        UpdateSoundHint();
    }

    /// <param name="advice">What to do when Windows plays through another device: then none of the sounds can be heard.</param>
    internal void ShowOutput(string? advice)
    {
        _outputAdvice = advice;
        UpdateSoundHint();
    }

    private void UpdateSoundHint()
    {
        SoundHint.Text = _outputAdvice
            ?? (_canPlay ? "Play some music and click a preset to hear it right away."
                : "Connect your base station to try presets here. You can still finish setup now and pick a preset later.");
        OutputBtn.Visibility = _outputAdvice != null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Offered only where there is a screen that BaseDeck can turn off.</summary>
    /// <param name="minutes">How long after the last sign of anybody; 0 is never.</param>
    internal void ShowScreen(bool offer, int minutes)
    {
        ScreenPart.Visibility = offer ? Visibility.Visible : Visibility.Collapsed;
        ScreenCheck.IsChecked = minutes > 0;
        ScreenHint.Text = $"The OLED screen can burn in when it's lit all day. This blanks it after {(minutes > 0 ? minutes : AwayMinutes)} minutes without activity and when Windows is locked. Any key or the dial wakes it. You can change the time in Settings.";
    }

    /// <summary>What the switch here chooses.</summary>
    internal const int AwayMinutes = 10;

    /// <summary>With a headset that is only shown there is no sound to choose and no volume to take over.</summary>
    internal void OnlyShown(bool only)
    {
        SoundCard.Visibility = KeysPart.Visibility = only ? Visibility.Collapsed : Visibility.Visible;
        StartHint.Text = only ? "BaseDeck needs to run in the tray to show battery status." : "BaseDeck needs to run in the tray for volume keys, screen blanking, and low-battery alerts.";
    }
}

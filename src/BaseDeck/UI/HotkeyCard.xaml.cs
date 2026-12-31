using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BaseDeck.Input;

namespace BaseDeck.UI;

/// <summary>Shows the global hotkeys on the Settings page and records new ones.</summary>
public partial class HotkeyCard : UserControl
{
    internal static string NameOf(HotkeyAction a) => a switch
    {
        HotkeyAction.NextPreset => "Next EQ preset",
        HotkeyAction.PreviousPreset => "Previous EQ preset",
        HotkeyAction.MicMute => "Mute or unmute mic",
        HotkeyAction.NoiseControl => "Switch ANC / Transparency",
        HotkeyAction.MixToGame => "Mix: more game",
        HotkeyAction.MixToChat => "Mix: more chat",
        _ => a.ToString(),
    };

    private readonly Dictionary<HotkeyAction, (Button Keys, Button Clear)> _rows = new();
    private HotkeySet? _set;
    private Action? _changed;
    private HotkeyAction? _recording;

    public HotkeyCard()
    {
        InitializeComponent();
        foreach (var a in HotkeySet.Actions)
        {
            int row = Rows.RowDefinitions.Count;
            Rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = NameOf(a), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 8) };
            var keys = new Button { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8, 5, 8, 5), MinHeight = 30 };
            var clear = new Button
            {
                Margin = new Thickness(6, 0, 0, 8), Padding = new Thickness(6), MinHeight = 30, ToolTip = "Remove this hotkey",
                Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11 },
            };
            AutomationProperties.SetName(clear, $"Remove hotkey: {NameOf(a)}");
            Grid.SetRow(name, row); Grid.SetRow(keys, row); Grid.SetRow(clear, row);
            Grid.SetColumn(keys, 1); Grid.SetColumn(clear, 2);
            keys.Click += (_, _) => { if (_recording == a) StopRecording(); else StartRecording(a); };
            keys.PreviewKeyDown += OnRecorderKey;
            keys.LostKeyboardFocus += (_, _) => { if (_recording == a) StopRecording(); };
            clear.Click += (_, _) => { Choose(a, null); _rows[a].Keys.Focus(); };
            Rows.Children.Add(name); Rows.Children.Add(keys); Rows.Children.Add(clear);
            _rows[a] = (keys, clear);
        }
        // Another program may have given its keys back meanwhile; and nothing is recorded where it can't be seen.
        IsVisibleChanged += (_, _) => { if (IsVisible) { _set?.Retry(); ShowKeys(); } else StopRecording(); };
    }

    internal void Connect(HotkeySet set, Action changed)
    {
        (_set, _changed) = (set, changed);
        ShowKeys();
    }

    internal void Disconnect() { StopRecording(); _set = null; }

    internal HotkeyAction? Recording => _recording;
    internal Button KeysButton(HotkeyAction a) => _rows[a].Keys;
    internal Button ClearButton(HotkeyAction a) => _rows[a].Clear;

    internal void ShowKeys()
    {
        if (_set == null) return;
        var taken = new List<string>();
        foreach (var (a, (keys, clear)) in _rows)
        {
            var chosen = _set[a];
            string text = _recording == a ? "Press keys…" : chosen?.ToString() ?? "Not set";
            keys.Content = text;
            bool isTaken = _set.IsTaken(a);
            keys.Use(ForegroundProperty, isTaken ? "Warn" : chosen == null && _recording != a ? "Dim" : "Fg");
            AutomationProperties.SetName(keys, $"{NameOf(a)}: {text}");
            clear.Visibility = chosen != null ? Visibility.Visible : Visibility.Hidden; // keeps its place
            if (isTaken) taken.Add(chosen.ToString()!);
        }
        if (_recording != null) return;
        if (taken.Count == 0) { if (_saysTaken) Say(""); return; } // the other app has given them back; what else is said there stays
        Say($"{string.Join(", ", taken)} {(taken.Count == 1 ? "isn't working because another app uses it" : "aren't working because other apps use them")}. Close that app or choose different keys.");
        _saysTaken = true;
    }

    /// <summary>The text below is about keys another app has.</summary>
    private bool _saysTaken;

    private void Say(string text)
    {
        _saysTaken = false;
        Status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Say(text);
    }

    private void StartRecording(HotkeyAction a)
    {
        if (_set == null) return;
        _set.Suspend();
        _recording = a;
        _rows[a].Keys.Focus();
        ShowKeys();
        Say("Press the keys together. Esc cancels, Backspace removes the hotkey.");
    }

    private void StopRecording(string text = "")
    {
        if (_recording == null) return;
        _recording = null;
        _set?.Resume();
        Say(text);
        ShowKeys();
    }

    private void OnRecorderKey(object sender, KeyEventArgs e)
    {
        if (_recording == null) return;
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        if (key == Key.Tab) { StopRecording(); return; } // goes on to the next control
        e.Handled = true;
        if (!e.IsRepeat) Record(key, Keyboard.Modifiers);
    }

    /// <summary>A key was pressed while recording.</summary>
    internal void Record(Key key, ModifierKeys held)
    {
        if (_recording is not { } a) return;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None) return; // the rest is still to come
        if (held == ModifierKeys.None && key == Key.Escape) { StopRecording(); return; }
        if (held == ModifierKeys.None && key is Key.Back or Key.Delete) { Choose(a, null); return; }
        if (held.HasFlag(ModifierKeys.Windows)) { Say("Windows keeps the Windows key for itself. Use Ctrl, Alt, and Shift."); return; }
        var modifiers = (held.HasFlag(ModifierKeys.Control) ? HotkeyModifiers.Ctrl : 0) | (held.HasFlag(ModifierKeys.Alt) ? HotkeyModifiers.Alt : 0) | (held.HasFlag(ModifierKeys.Shift) ? HotkeyModifiers.Shift : 0);
        Choose(a, new Hotkey(modifiers, KeyInterop.VirtualKeyFromKey(key)));
    }

    /// <summary>What doesn't work is explained, and the recorder goes on listening.</summary>
    private void Choose(HotkeyAction a, Hotkey? keys)
    {
        if (_set == null) return;
        if (_set.Choose(a, keys, NameOf) is string why) { Say(why); return; }
        _changed?.Invoke();
        string done = keys is not { } k ? "Hotkey removed." : k.Types() is string types ? $"{k} is set. On your keyboard these keys also type {types} (AltGr), which won't work while BaseDeck is running." : $"{k} is set.";
        if (_recording != null) StopRecording(done); else { Say(done); ShowKeys(); }
    }
}

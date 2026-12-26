using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BaseDeck.Sound;

namespace BaseDeck.UI;

/// <summary>One side of the comparison.</summary>
internal sealed record BlindChoice(string Name, double[] Gains, string? PresetKey)
{
    /// <summary>What a screen reader says for it in the lists.</summary>
    public override string ToString() => Name;
}

/// <summary>Compares two EQs on the headset itself without telling which is playing.</summary>
public partial class BlindWindow : Window
{
    private readonly Func<double[], Task<bool>> _play;
    private readonly Func<ILoopPlayer> _newPlayer;
    private readonly TimeSpan _fade;
    private ILoopPlayer? _player;
    private BlindTest? _test;
    private float[]? _music;
    private string? _file;
    private BlindChoice[] _sides = [];
    private float[] _levels = [];
    private int _wanted;       // the sound that should play, 1 or 2
    private Task _switch = Task.CompletedTask;
    private bool _ended;

    /// <param name="play">Puts an EQ on the headset without keeping it; false when that didn't work.</param>
    /// <param name="fade">How long the music takes to fall silent, with everything still on its way to the ear.</param>
    internal BlindWindow(IReadOnlyList<BlindChoice> choices, int first, int second, Func<double[], Task<bool>> play, Func<ILoopPlayer> newPlayer, TimeSpan? fade = null)
    {
        _play = play;
        _newPlayer = newPlayer;
        _fade = fade ?? TimeSpan.FromMilliseconds(160);
        InitializeComponent();
        FirstBox.ItemsSource = SecondBox.ItemsSource = choices;
        FirstBox.SelectedIndex = first;
        SecondBox.SelectedIndex = second;
        ShowMusic();
        this.OwnTitleBar();
        Closed += (_, _) => { _ended = true; EndSound(); };
    }

    internal BlindTest? Test => _test;
    /// <summary>The preset to keep, when the user said so.</summary>
    internal BlindChoice? Use { get; private set; }

    private void ShowMusic() => MusicText.Text = _file == null ? "Built-in test track (drums, bass, chords, vocals)" : Path.GetFileNameWithoutExtension(_file);

    private void OnFile(object sender, RoutedEventArgs e)
    {
        var ask = new Microsoft.Win32.OpenFileDialog { Title = "Choose an audio file", Filter = "Music|*.mp3;*.m4a;*.aac;*.flac;*.wma;*.wav;*.mp4|All files|*.*" };
        if (ask.ShowDialog(this) != true) return;
        _file = ask.FileName;
        _music = null;
        ShowMusic();
    }

    private async void OnStart(object sender, RoutedEventArgs e) => await StartAsync();

    internal async Task StartAsync()
    {
        if (FirstBox.SelectedItem is not BlindChoice a || SecondBox.SelectedItem is not BlindChoice b) return;
        if (a.Gains.SequenceEqual(b.Gains)) { SetupNote.Text = "Both EQs are identical. Pick two different ones."; SetupNote.SayAgain(); return; }
        StartBtn.IsEnabled = FileBtn.IsEnabled = false;
        SetupNote.Say("Matching loudness…");
        try
        {
            string? file = _file;
            var (music, trims) = await Task.Run(() =>
            {
                var m = _music ?? (file == null ? TestClip.Make() : AudioFile.ReadLoudestPart(file));
                return (m, Loudness.Match(m, a.Gains, b.Gains));
            });
            if (_ended) return;
            _music = music;
            _sides = [a, b];
            _levels = trims.Select(t => (float)Math.Pow(10, t / 20)).ToArray();
            _test = new BlindTest();
            EndSound();
            _player = _newPlayer();
            _player.Failed += why => Dispatcher.BeginInvoke(() => Break(why));
            _player.Start(music);
            Hear1.IsEnabled = Hear2.IsEnabled = true;
            StopBtn.Content = "Stop";
            Setup.Visibility = Outcome.Visibility = Visibility.Collapsed;
            Play.Visibility = Visibility.Visible;
            NextRound();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            App.Log(ex);
            SetupNote.Say(ex is DllNotFoundException ? "This edition of Windows is missing Media Foundation codecs and can't decode audio files. You can still use the built-in test track." : ex.Message);
            if (_file != null) { _file = null; ShowMusic(); }
        }
        finally
        {
            StartBtn.IsEnabled = FileBtn.IsEnabled = true;
            if (Setup.IsVisible) StartBtn.Focus(); // it was lost while the button was off
        }
    }

    private void NextRound()
    {
        RoundText.Say($"Round {_test!.Round + 1} of {BlindTest.Rounds}");
        PlayNote.Text = "";
        Hear1.Focus(); // the answers are off until both were heard
        _heard = 0;
        ShowHeard();
        _ = HearAsync(1);
    }
    private int _heard; // which sounds really played in this round: 1, 2, or both (3)

    private void ShowHeard() => Better0.IsEnabled = Better1.IsEnabled = Better2.IsEnabled = _heard == 3;

    private void OnHear(object sender, RoutedEventArgs e) => _ = HearAsync(sender == Hear1 ? 1 : 2);

    /// <summary>
    /// Silence, the other EQ, sound again. Choosing the sound that is already playing takes the same way,
    /// so nothing about the change gives anything away.
    /// </summary>
    internal Task HearAsync(int number)
    {
        _wanted = number;
        Hear1.IsChecked = number == 1;
        Hear2.IsChecked = number == 2;
        return _switch.IsCompleted ? _switch = SwitchAsync() : _switch; // the one under way takes the newest
    }

    private async Task SwitchAsync()
    {
        while (!_ended && _player is { } player && _test is { Done: false } test)
        {
            int number = _wanted, round = test.Round, side = test.Behind(number);
            player.Level = 0;
            await Task.Delay(_fade);
            if (_ended || player != _player) return;
            if (!await _play(_sides[side].Gains)) { Break("Lost connection to the headset."); return; }
            await Task.Delay(_fade);
            if (_ended || player != _player || test.Done) return;
            if (number != _wanted || round != test.Round) continue;
            player.Level = _levels[side];
            _heard |= number;
            ShowHeard();
            return;
        }
    }

    private void OnAnswer(object sender, RoutedEventArgs e) => Answer(int.Parse((string)((Button)sender).Tag));

    internal void Answer(int number)
    {
        if (_test is not { Done: false } || _heard != 3) return;
        _test.Answer(number);
        if (!_test.Done) { NextRound(); return; }
        EndSound();
        var (title, text) = _test.Result(_sides[0].Name, _sides[1].Name);
        ResultText.Text = text;
        UseBtn.Visibility = _test.Favourite != null ? Visibility.Visible : Visibility.Collapsed;
        UseBtn.Content = "Use this one"; // a long name would push the other buttons out of the window
        System.Windows.Automation.AutomationProperties.SetName(UseBtn, _test.Favourite is int f ? $"Use this one: {_sides[f].Name}" : "");
        Play.Visibility = Visibility.Collapsed;
        Outcome.Visibility = Visibility.Visible;
        ResultTitle.Text = title;
        ResultTitle.SayAgain(); // the second time it may be the same
        (UseBtn.IsVisible ? UseBtn : CloseBtn).Focus();
    }

    private void Break(string why)
    {
        if (_ended) return;
        EndSound();
        _test = null;
        PlayNote.Say(why + " The comparison stopped.");
        Hear1.IsEnabled = Hear2.IsEnabled = Better0.IsEnabled = Better1.IsEnabled = Better2.IsEnabled = false;
        StopBtn.Content = "Close";
        StopBtn.Focus();
    }

    private void OnAgain(object sender, RoutedEventArgs e)
    {
        Outcome.Visibility = Visibility.Collapsed;
        Setup.Visibility = Visibility.Visible;
        SetupNote.Say("Try a different track to compare again.");
        FirstBox.Focus();
    }

    private void OnUse(object sender, RoutedEventArgs e)
    {
        Use = _test?.Favourite is int f ? _sides[f] : null;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Play.Visibility != Visibility.Visible || _test == null || Keyboard.Modifiers != ModifierKeys.None) return;
        int n = e.Key switch { Key.D1 or Key.NumPad1 => 1, Key.D2 or Key.NumPad2 => 2, _ => 0 };
        if (n == 0) return;
        e.Handled = true;
        _ = HearAsync(n);
    }

    private void EndSound()
    {
        _player?.Dispose();
        _player = null;
    }
}

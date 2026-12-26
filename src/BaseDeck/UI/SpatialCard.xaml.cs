using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BaseDeck.Sound;

namespace BaseDeck.UI;

/// <summary>
/// Windows' 3D sound for the headset, and a sample of BaseDeck's own. Looks at Windows only while it is on screen,
/// changes the setting only on a click, and keeps no memory of it: the choice is Windows' and the user's.
/// </summary>
public partial class SpatialCard : UserControl
{
    private readonly DispatcherTimer _walk = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Stopwatch _since = new();
    private AppServices? _services;
    private Window? _window;
    private string? _endpoint;
    private ushort? _model;
    private SpatialState? _state;
    private int _seq;
    private bool _filling, _changing, _refreshQueued;
    /// <summary>What a question or a refusal is about: the format that was clicked, and the one chosen in Windows then.</summary>
    private string? _wanted, _instead;
    private (byte[] Stereo, byte[] Around)? _sounds;
    private int _playSeq;

    public SpatialCard()
    {
        InitializeComponent();
        _walk.Tick += (_, _) => Walk();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _ = RefreshAsync(); return; }
            StopPlaying();
            _sounds = null; // 3 MB
        };
    }

    internal void Start(AppServices services)
    {
        _services = services;
        services.Audio.DevicesChanged += QueueRefresh;
        services.Audio.DefaultOutputChanged += OnDefaultOutput;
        _window = Window.GetWindow(this);
        if (_window != null) _window.Activated += OnActivated;
        _ = RefreshAsync();
    }

    internal void Stop()
    {
        if (_services == null) return;
        StopPlaying();
        _services.Audio.DevicesChanged -= QueueRefresh;
        _services.Audio.DefaultOutputChanged -= OnDefaultOutput;
        if (_window != null) _window.Activated -= OnActivated;
        _services = null;
    }

    /// <summary>The product id of a headset other than the Nova Pro Wireless.</summary>
    internal void Use(ushort? model)
    {
        if (_model == model) return;
        _model = model;
        QueueRefresh();
    }

    private void OnActivated(object? sender, EventArgs e) => _ = RefreshAsync(); // perhaps back from Windows' settings
    private void OnDefaultOutput(string? id) => QueueRefresh();

    /// <summary>Devices come and go in bursts, on a system thread.</summary>
    private void QueueRefresh() => Dispatcher.BeginInvoke(async () =>
    {
        if (_refreshQueued || !IsVisible) return;
        _refreshQueued = true;
        await Task.Delay(300);
        _refreshQueued = false;
        await RefreshAsync();
    });

    private async Task RefreshAsync()
    {
        if (_services is not { } s || _changing || !IsVisible) return;
        int seq = ++_seq;
        SpatialState? state = null;
        using (var output = s.Audio.FindHeadsetOutput(_model)) _endpoint = output?.Id;
        if (_endpoint is { } id)
        {
            try { state = await Task.Run(() => s.Spatial.Read(id)); }
            catch (Exception e) { App.Log(e); }
        }
        if (seq != _seq || _changing || _services == null) return;
        _state = state;
        bool keyboard = Ask.IsKeyboardFocusWithin;
        if (_wanted != null && state?.Chosen != _instead) CloseAsk(); // changed in Windows' settings meanwhile, or unplugged
        Show();
        if (keyboard && !Ask.IsVisible) FocusChoice();
    }

    private void Show()
    {
        bool can = _state is { Supported: true } && !_changing;
        OffBtn.IsEnabled = SonicBtn.IsEnabled = can;
        _filling = true;
        OffBtn.IsChecked = _state is { Supported: true, Chosen: SpatialFormat.Off };
        SonicBtn.IsChecked = _state is { Supported: true, Chosen: SpatialFormat.WindowsSonic };
        _filling = false;
        StateText.Say(_state switch
        {
            _ when _changing => "Applying change. Audio may pause briefly.",
            _ when _endpoint == null => "Windows doesn't list the headset as an audio output. Connect it to change this setting.",
            null => "Couldn't read 3D sound status from Windows. You can check or change it in Windows sound settings.",
            { Supported: false } => "Windows doesn't offer 3D sound for this headset right now. Check Windows sound settings for details.",
            { Chosen: SpatialFormat.Off } => "3D sound is off for the headset.",
            { } on when on.Active != on.Chosen => $"{SpatialFormat.NameOf(on.Chosen)} is selected for the headset, but isn't active right now.",
            { Chosen: SpatialFormat.WindowsSonic } => "Windows Sonic is on for the headset.",
            { } other => $"{SpatialFormat.NameOf(other.Chosen)} is active for the headset. BaseDeck leaves it unchanged.",
        });
        if (!_walk.IsEnabled) ShowDemoHint();
    }

    // Changing it

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        if (_filling || _state is not { } now) return;
        string wanted = sender == SonicBtn ? SpatialFormat.WindowsSonic : SpatialFormat.Off;
        CloseAsk();
        if (IsOurs(now.Chosen)) await ChangeAsync(wanted, now.Chosen);
        else AskFirst(wanted, now.Chosen);
    }

    private static bool IsOurs(string format) => format is SpatialFormat.Off or SpatialFormat.WindowsSonic;

    private void AskFirst(string wanted, string chosen)
    {
        string old = SpatialFormat.NameOf(chosen);
        (_wanted, _instead) = (wanted, chosen);
        AskText.Text = wanted == SpatialFormat.Off ? $"Turn off {old}? You can turn it back on anytime in Windows sound settings."
            : $"Replace {old} with Windows Sonic? You can switch back to {old} anytime in Windows sound settings.";
        ReplaceBtn.Content = wanted == SpatialFormat.Off ? "Turn off" : "Replace";
        ReplaceBtn.Visibility = Visibility.Visible;
        KeepBtn.Content = "Keep " + old;
        Show(); // nothing has changed yet
        Ask.Visibility = Visibility.Visible;
        AskText.SayAgain();
        KeepBtn.Focus();
    }

    private async void OnReplace(object sender, RoutedEventArgs e)
    {
        if (_wanted is not { } wanted || _instead is not { } old) return;
        CloseAsk();
        FocusChoice();
        await ChangeAsync(wanted, old);
    }

    private void OnKeep(object sender, RoutedEventArgs e) { CloseAsk(); FocusChoice(); }

    private void CloseAsk()
    {
        _wanted = _instead = null;
        Ask.Visibility = Visibility.Collapsed;
    }

    /// <param name="old">What the user knows is being replaced.</param>
    private async Task ChangeAsync(string format, string old)
    {
        if (_services is not { } s || _endpoint is not { } id || _changing) return;
        bool keyboard = IsKeyboardFocusWithin;
        _changing = true;
        _seq++; // an answer that is still on its way is out of date
        Show();
        // Windows' settings may be open next to this window, and something else chosen there a moment ago.
        SpatialState? now = null;
        try { now = await Task.Run(() => s.Spatial.Read(id)); }
        catch (Exception e) { App.Log(e); } // the change itself will say what is wrong
        if (now is { } fresh && fresh.Chosen != old && !IsOurs(fresh.Chosen))
        {
            _changing = false;
            if (_services == null) return;
            _state = fresh;
            AskFirst(format, fresh.Chosen);
            return;
        }
        SpatialChange change;
        try { change = await s.Spatial.SetAsync(id, format); }
        catch (Exception e) { App.Log(e); change = new(false, "Windows reported an error."); }
        _changing = false;
        if (_services == null) return;
        await RefreshAsync();
        // Not when it did work after all, only late; and without the headset the card says already what is missing.
        if (!change.Done && _services != null && _endpoint != null && _state?.Chosen != format)
        {
            (_wanted, _instead) = (format, _state?.Chosen);
            bool opened = s.Spatial.OpenSettings(id);
            string choice = format == SpatialFormat.Off ? "Off" : "Windows Sonic for Headphones";
            AskText.Text = $"Couldn't apply the change. {change.Why} " + (opened ? $"Windows sound settings are open now; under Spatial sound, choose {choice}."
                : $"Open Windows Settings > System > Sound, select the headset, and under Spatial sound choose {choice}.");
            ReplaceBtn.Visibility = Visibility.Collapsed;
            KeepBtn.Content = "OK";
            Ask.Visibility = Visibility.Visible;
            AskText.SayAgain();
        }
        if (keyboard) FocusChoice(); // it was lost while the buttons were off
    }

    private void FocusChoice() => _ = Ask.IsVisible ? KeepBtn.Focus() : SonicBtn.IsChecked == true ? SonicBtn.Focus() : OffBtn.Focus();

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        if (_services?.Spatial.OpenSettings(_endpoint) != false) return;
        AskText.Text = "Couldn't open Windows Settings. Open Settings > System > Sound manually and select the headset.";
        _wanted = _instead = null;
        ReplaceBtn.Visibility = Visibility.Collapsed;
        KeepBtn.Content = "OK";
        Ask.Visibility = Visibility.Visible;
        AskText.SayAgain();
    }

    // Hear the difference

    private async void OnPlayStereo(object sender, RoutedEventArgs e) => await PlayAsync(around: false);
    private async void OnPlayAround(object sender, RoutedEventArgs e) => await PlayAsync(around: true);
    private void OnStop(object sender, RoutedEventArgs e) => StopPlaying();

    private async Task PlayAsync(bool around)
    {
        StopPlaying();
        int seq = _playSeq;
        (byte[] Stereo, byte[] Around) sounds;
        if (_sounds is { } cached) sounds = cached;
        else
        {
            StereoBtn.IsEnabled = AroundBtn.IsEnabled = false;
            DemoText.Text = "Preparing audio sample…";
            try
            {
                sounds = await Task.Run(() =>
                {
                    var (stereo, surround) = BinauralDemo.Render();
                    return (Stereo: BinauralDemo.Wav(stereo), Around: BinauralDemo.Wav(surround));
                });
            }
            finally { StereoBtn.IsEnabled = AroundBtn.IsEnabled = true; }
        }
        if (seq != _playSeq || _services is not { } s || !IsVisible) return;
        _sounds = sounds;
        if (s.PlaySound?.Invoke(around ? sounds.Around : sounds.Stereo) == false)
        {
            DemoText.Text = "Windows couldn't play the sample. Make sure an audio output is selected in Windows.";
            return;
        }
        _playing = (around ? "In 3D" : "In stereo") + (s.PlaySound == null ? ", without sound in this demo" : "");
        StopBtn.IsEnabled = true;
        _since.Restart();
        _walk.Start();
        Walk();
    }

    private string _playing = "";

    private void Walk()
    {
        double t = _since.Elapsed.TotalSeconds;
        if (t >= BinauralDemo.Seconds) { StopPlaying(); return; }
        double angle = BinauralDemo.DirectionAt(t);
        PlaceSteps(angle);
        string text = _playing + ": " + (int)Math.Round(angle / 45) switch
        {
            1 => "front right", 2 => "right", 3 => "behind you, right", 4 => "behind you", 5 => "behind you, left", 6 => "left", 7 => "front left", _ => "in front of you",
        };
        if (DemoText.Text != text) DemoText.Text = text;
    }

    private void PlaceSteps(double angle)
    {
        Canvas.SetLeft(Steps, 42 + 34 * Math.Sin(angle * Math.PI / 180) - Steps.Width / 2);
        Canvas.SetTop(Steps, 42 - 34 * Math.Cos(angle * Math.PI / 180) - Steps.Height / 2);
    }

    private void StopPlaying()
    {
        _playSeq++;
        if (_walk.IsEnabled) _services?.PlaySound?.Invoke(null);
        _walk.Stop();
        PlaceSteps(0);
        StopBtn.IsEnabled = false;
        ShowDemoHint();
    }

    private void ShowDemoHint() => DemoText.Text = _endpoint != null && _services?.Audio.IsDefaultOutput(_endpoint) == false
        ? "Windows is playing through another device. Select the headset as your output to hear this sample." : "8-second sample. Both versions are loudness-matched.";
}

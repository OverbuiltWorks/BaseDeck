using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BaseDeck.Sound;

namespace BaseDeck.UI;

/// <summary>A meter that never stands still. To a screen reader a progress bar would be news with every movement; this is only a name.</summary>
public sealed class LevelBar : ProgressBar
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);
}

/// <summary>Microphone processing: the three steps to other programs, how the voice sounds, and hearing it yourself.</summary>
public partial class MicPage : UserControl
{
    private const string CablePage = "https://vb-audio.com/Cable/";
    private static readonly string[] NoiseNames = ["Off", "Light", "Medium", "Strong"];
    private static readonly string[] NoiseNotes =
    [
        "No noise reduction. Others hear everything your mic picks up.",
        "Softens light background noise like fans or a PC.",
        "Keeps your voice natural while cutting steady room noise. Best for most setups.",
        "Maximum noise reduction. Quiet speech may sound thinner; pair with Silence between words to block typing.",
    ];

    private readonly RadioButton[] _noise = new RadioButton[4], _shapes = new RadioButton[VoiceSettings.Shapes.Length];
    private readonly Slider[] _bands = new Slider[VoiceSettings.BandCount];
    private readonly TextBlock[] _bandValues = new TextBlock[VoiceSettings.BandCount];
    /// <summary>Levels and progress: runs only while the page is shown and there is something to see.</summary>
    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(66) };

    private VoicePreferences _prefs = new();
    private VoiceEngine _engine = null!;
    private HearYourself _test = null!;
    private IVoiceDevices _devices = null!;
    private Action _soundChanged = null!, _routeChanged = null!, _headsetPage = null!;
    private Action<string> _open = null!;
    private bool _filling;
    private int _look;
    private long _lookAgainAt;
    private double _before = MinDb, _after = MinDb;
    private SoundDevice[] _microphones = [], _outputs = [];
    private bool _looked, _lookFailed;
    private string? _whySilent;

    private const double MinDb = -60;

    /// <summary>An entry in the lists of devices; no id stands for "find it yourself".</summary>
    private sealed record Choice(string? Id, string Name) { public override string ToString() => Name; }

    public MicPage()
    {
        InitializeComponent();
        for (int i = 0; i < NoiseNames.Length; i++)
        {
            _noise[i] = Segment(NoiseNames[i], "Noise removal " + NoiseNames[i].ToLowerInvariant(), "voicenoise", NoiseHost);
            _noise[i].Checked += (_, _) => Changed();
        }
        for (int i = 0; i < _shapes.Length; i++)
        {
            _shapes[i] = Segment(VoiceSettings.Shapes[i].Name, "Voice " + VoiceSettings.Shapes[i].Name.ToLowerInvariant(), "voiceshape", ShapeHost);
            _shapes[i].Checked += (_, _) => Changed();
        }
        for (int i = 0; i < _bands.Length; i++) AddBand(i);
        foreach (var bar in new[] { LevelBefore, LevelAfter }) { bar.Minimum = MinDb; bar.Maximum = 0; bar.Value = MinDb; }
        _live.Tick += (_, _) => ShowLive();
        IsVisibleChanged += (_, _) => OnShown();
    }

    private RadioButton Segment(string text, string name, string group, Panel host)
    {
        var b = new RadioButton { Content = text, GroupName = group, Style = (Style)FindResource("Seg") };
        AutomationProperties.SetName(b, name);
        host.Children.Add(b);
        return b;
    }

    private void AddBand(int i)
    {
        var band = VoiceSettings.Bands[i];
        var value = _bandValues[i] = new TextBlock { FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center };
        var slider = _bands[i] = new Slider
        {
            Style = (Style)FindResource("EqSlider"), Height = 96, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4),
            Minimum = -VoiceSettings.MaxBandGain, Maximum = VoiceSettings.MaxBandGain, ToolTip = "Double-click to reset to 0 dB",
        };
        slider.MouseDoubleClick += (_, _) => slider.Value = 0;
        slider.KeepFinger();
        AutomationProperties.SetName(slider, $"Voice {band.Name.ToLowerInvariant()}, {band.Label}");
        slider.ValueChanged += (_, _) => Changed();
        var name = new TextBlock { Text = band.Name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
        var label = new TextBlock { Text = band.Label, Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Center };
        BandHost.Children.Add(new StackPanel { Children = { value, slider, name, label } });
    }

    /// <param name="soundChanged">How the voice sounds has changed.</param>
    /// <param name="routeChanged">On or off, or another device.</param>
    internal void Connect(VoicePreferences prefs, VoiceEngine engine, HearYourself test, IVoiceDevices devices, Action soundChanged, Action routeChanged, Action headsetPage, Action<string> open)
    {
        (_prefs, _engine, _test, _devices, _soundChanged, _routeChanged, _headsetPage, _open) = (prefs, engine, test, devices, soundChanged, routeChanged, headsetPage, open);
        _filling = true;
        _noise[prefs.NoiseRemoval].IsChecked = true;
        _shapes[Array.FindIndex(VoiceSettings.Shapes, s => s.Name == prefs.Shape)].IsChecked = true;
        GateCheck.IsChecked = prefs.Gate;
        EvenCheck.IsChecked = prefs.EvenLoudness;
        for (int i = 0; i < _bands.Length; i++) _bands[i].Value = prefs.Bands[i];
        _filling = false;
        ShowSound();
        ShowState();
        ShowTest();
        // What was changed under More should be found again.
        if (prefs.Microphone != null || prefs.Output != null || prefs.Bands.Any(b => b != 0)) OnMore(this, new());
        if (IsVisible) OnShown();
    }

    internal void Disconnect() => _live.Stop();

    // ---- How the voice sounds --------------------------------------------------------------------------------------------

    private void Changed()
    {
        if (_filling) return;
        _prefs.NoiseRemoval = Math.Max(0, Array.FindIndex(_noise, b => b.IsChecked == true));
        _prefs.Shape = VoiceSettings.Shapes[Math.Max(0, Array.FindIndex(_shapes, b => b.IsChecked == true))].Name;
        _prefs.Gate = GateCheck.IsChecked == true;
        _prefs.EvenLoudness = EvenCheck.IsChecked == true;
        for (int i = 0; i < _bands.Length; i++) _prefs.Bands[i] = _bands[i].Value;
        ShowSound();
        _soundChanged();
    }

    private void ShowSound()
    {
        NoiseNote.Text = NoiseNotes[_prefs.NoiseRemoval];
        ShapeNote.Text = VoiceSettings.Shapes.First(s => s.Name == _prefs.Shape).About;
        for (int i = 0; i < _bands.Length; i++) _bandValues[i].Text = _prefs.Bands[i] == 0 ? "0" : $"{_prefs.Bands[i]:+0.#;-0.#}";
        FlatBtn.Switch(_prefs.Bands.Any(b => b != 0), _bands[0]);
    }

    private void OnOption(object sender, RoutedEventArgs e) => Changed();

    private void OnFlat(object sender, RoutedEventArgs e)
    {
        _filling = true;
        foreach (var s in _bands) s.Value = 0;
        _filling = false;
        Changed();
    }

    internal void OnMore(object sender, RoutedEventArgs e)
    {
        bool open = MorePanel.Visibility != Visibility.Visible;
        MorePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MoreBtn.Content = open ? "Less" : "More";
        if (open && sender == MoreBtn) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => BandHost.BringIntoView());
    }

    // ---- The three steps -------------------------------------------------------------------------------------------------

    private void OnShown()
    {
        if (_engine == null) return;
        if (IsVisible) { LookAtDevices(); ShowState(); }
        else _test.Forget();
        SetLive();
    }

    /// <summary>A device came or went.</summary>
    internal void DevicesChanged() { if (IsVisible) LookAtDevices(); }

    private async void LookAtDevices()
    {
        int look = ++_look;
        try
        {
            var devices = _devices;
            var (microphones, outputs, playing) = await Task.Run(() => (devices.Microphones(), devices.Outputs(), devices.DefaultOutput()));
            if (look != _look) return;
            (_microphones, _outputs, _looked, _lookFailed) = (microphones, outputs, true, false);
            WrongOutput.Visibility = outputs.FirstOrDefault(d => d.Id == playing) is { IsCable: true, IsVoiceMeeter: false } ? Visibility.Visible : Visibility.Collapsed;
            FillDevices();
            ShowState();
        }
        catch (Exception e)
        {
            App.Log(e);
            if (look != _look) return;
            _lookFailed = true;
            ShowState();
        }
    }

    private void FillDevices()
    {
        _filling = true;
        Fill(MicrophoneBox, "Headset microphone", VoiceDevices.UsableMicrophones(_microphones), _prefs.Microphone, "Selected microphone (not connected)");
        Fill(OutputBox, "Virtual cable", VoiceDevices.UsableOutputs(_outputs), _prefs.Output, "Selected output (not connected)");
        _filling = false;

        static void Fill(ComboBox box, string standard, SoundDevice[] devices, string? chosen, string missing)
        {
            var list = devices.Select(d => new Choice(d.Id, d.Name)).Prepend(new Choice(null, standard)).ToList();
            if (chosen != null && list.All(c => c.Id != chosen)) list.Add(new(chosen, missing));
            box.ItemsSource = list;
            box.SelectedItem = list.First(c => c.Id == chosen);
        }
    }

    private void OnDevice(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || MicrophoneBox.SelectedItem is not Choice microphone || OutputBox.SelectedItem is not Choice output) return;
        if (microphone.Id != _prefs.Microphone) _test.Forget(); // that was another microphone
        (_prefs.Microphone, _prefs.Output) = (microphone.Id, output.Id);
        ShowState();
        _routeChanged();
    }

    private void OnSwitch(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        _prefs.On = OnCheck.IsChecked == true;
        _routeChanged();
    }

    private (bool On, string? Note) _start = (true, null);
    internal event Action? StartRequested;

    /// <summary>Whether BaseDeck starts with Windows, and what the user should know about that.</summary>
    internal void ShowStart(bool on, string? note, bool canStart = true)
    {
        StartBtn.Visibility = canStart ? Visibility.Visible : Visibility.Collapsed;
        _start = (on, note);
        ShowStart();
    }

    private void ShowStart()
    {
        bool show = _prefs.On && !_start.On, focused = StartBtn.IsKeyboardFocused;
        StartPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        StartText.Say(show ? "BaseDeck isn't set to start with Windows. After a restart, other apps won't receive mic audio until you open it." + (_start.Note?.Length > 0 ? " " + _start.Note : "") : "");
        if (!show && focused) OnCheck.Focus(); // the button is gone
    }

    private void OnStartWithWindows(object sender, RoutedEventArgs e) => StartRequested?.Invoke();

    private bool Working => _engine.State == VoiceState.On;

    internal void ShowReadOnlyModel(bool readOnlyModel)
    {
        HeadsetMicNote.Text = readOnlyModel
            ? "BaseDeck only reads this headset. Adjust microphone volume in Windows sound settings or on the headset."
            : "Too quiet or too loud? Microphone volume and sidetone are on the Headset page.";
    }

    /// <param name="whySilent">Why the headset's microphone gives no sound although it is there, or null.</param>
    internal void ShowHeadset(string? whySilent)
    {
        if (_engine == null || whySilent == _whySilent) return;
        _whySilent = whySilent;
        ShowTest();
    }

    /// <summary>Only the headset's own microphone goes silent with it.</summary>
    private string? WhySilent => _prefs.Microphone == null ? _whySilent : null;

    /// <summary>The engine, the devices or the headset changed.</summary>
    internal void ShowState()
    {
        if (_engine == null) return;
        _filling = true;
        OnCheck.IsChecked = _prefs.On;
        _filling = false;
        ShowStart();

        var output = VoiceDevices.Output(_outputs, _prefs.Output);
        bool cable = output?.IsCable == true;
        Mark(Mark1, 1, cable);
        CableText.Text = _lookFailed ? "Windows Audio isn't responding, so BaseDeck can't check for a virtual cable. Restart your PC."
            : !_looked ? "Checking for a virtual cable…"
            : cable ? $"Found: {output!.Name}"
            : output != null ? $"Voice output is routed to {output.Name} (selected under More), which isn't a virtual cable."
            : "None found. Download VB-CABLE (free donationware by VB-Audio), extract it, run setup as administrator, and restart your PC.";
        GetCableBtn.Visibility = _looked && !_lookFailed && !cable ? Visibility.Visible : Visibility.Collapsed;
        OutputNote.Visibility = output is { IsCable: false } ? Visibility.Visible : Visibility.Collapsed;

        var (text, colour) = Describe(_engine, _prefs, WhySilent);
        Mark(Mark2, 2, Working);
        StateText.Say(_engine.State == VoiceState.Off && _test.State == TestState.Recording ? "Off. The microphone is only open while recording." : text);
        StateText.Use(TextBlock.ForegroundProperty, colour);
        PrivacyBtn.Visibility = _engine.State == VoiceState.Blocked ? Visibility.Visible : Visibility.Collapsed;

        FarEndText.Text = output != null && VoiceDevices.FarEnd(output, _microphones) is { } end ? end.Name : "CABLE Output";
        if (!Working) ShowListeners([]);
        SetLive();
    }

    /// <summary>The state in words, with the name of the colour for them.</summary>
    internal static (string Text, string Colour) Describe(VoiceEngine engine, VoicePreferences prefs, string? whySilent = null) => engine.State switch
    {
        // It was in use, so a program may still be set to it.
        VoiceState.Off when prefs.Used => ("Off. Microphone closed. Apps listening to the virtual cable will hear nothing; switch them back to your real mic or turn this on.", "Dim"),
        VoiceState.Off => ("Off. Microphone closed.", "Dim"),
        VoiceState.Starting => ("Starting…", "Dim"),
        VoiceState.On when engine.Plain => ("On, but voice processing failed. Others are hearing your raw mic. Toggle this off and on to retry.", "Warn"),
        VoiceState.On when whySilent != null => ($"On, but {whySilent}.", "Warn"),
        VoiceState.On => ("On. Other apps can hear you.", "Good"),
        VoiceState.NoMicrophone => (prefs.Microphone == null ? "Waiting for the headset microphone. Check that the base station is connected via USB."
            : "Waiting for the microphone selected under More. Connect it or pick another.", "Warn"),
        VoiceState.NoCable => (prefs.Output == null ? "Waiting for a virtual cable. See step 1." : "Waiting for the output selected under More. Connect it or pick another.", "Warn"),
        VoiceState.Blocked => ("Windows is blocking microphone access. Enable microphone access for desktop apps in Privacy settings.", "Warn"),
        VoiceState.InUse => ("Another app has exclusive access to the mic or virtual cable. Close it to reconnect automatically.", "Warn"),
        _ => ("The microphone or virtual cable isn't responding. BaseDeck will keep retrying.", "Warn"),
    };

    private static void Mark(Border mark, int number, bool done)
    {
        var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12 };
        if (done) { t.Text = "\uE73E"; t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"); }
        else t.Text = number.ToString();
        t.Use(TextBlock.ForegroundProperty, done ? "Bg" : "Fg");
        mark.Use(Border.BackgroundProperty, done ? "Good" : "Subtle");
        AutomationProperties.SetName(t, done ? $"Step {number}, done" : $"Step {number}");
        mark.Child = t;
    }

    private void ShowListeners(string[] programs)
    {
        Mark(Mark3, 3, programs.Length > 0);
        ListenText.Visibility = programs.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ListenText.Say(programs.Length switch { 0 => "", 1 => $"{programs[0]} is listening.", _ => $"{string.Join(", ", programs[..^1])} and {programs[^1]} are listening." });
    }

    private void OnGetCable(object sender, RoutedEventArgs e) => _open(CablePage);
    private void OnSoundSettings(object sender, RoutedEventArgs e) => _open("ms-settings:sound");
    private void OnPrivacy(object sender, RoutedEventArgs e) => _open("ms-settings:privacy-microphone");
    private void OnHeadsetPage(object sender, RoutedEventArgs e) => _headsetPage();

    // ---- Levels, progress, listeners -------------------------------------------------------------------------------------

    /// <summary>Also when the window is minimised or back: a minimised one counts as visible.</summary>
    internal void SetLive()
    {
        if (_engine == null) return;
        bool live = IsVisible && Window.GetWindow(this)?.WindowState != WindowState.Minimized && (Working || _test.State is TestState.Recording or TestState.PlayingBefore or TestState.PlayingAfter);
        if (live == _live.IsEnabled) return;
        _live.IsEnabled = live;
        if (!live) { _before = _after = MinDb; LevelBefore.Value = LevelAfter.Value = MinDb; }
    }

    private void ShowLive()
    {
        var (before, after) = _engine.TakeLevels();
        if (!Working) before = _test.TakeLevel();
        // Up at once, down calmly, like any level meter.
        LevelBefore.Value = _before = Math.Max(VoiceChain.Db(before), Math.Max(MinDb, _before - 3));
        LevelAfter.Value = _after = Math.Max(VoiceChain.Db(after), Math.Max(MinDb, _after - 3));
        TestBar.Value = _test.Progress;
        if (Working && Environment.TickCount64 >= _lookAgainAt) LookForListeners();
    }

    /// <summary>Every two seconds while the page is shown: does a program record from the cable?</summary>
    private async void LookForListeners()
    {
        _lookAgainAt = Environment.TickCount64 + 2000;
        if (_engine.Output is not { } output || VoiceDevices.FarEnd(output, _microphones) is not { } end) return;
        try
        {
            var devices = _devices;
            var programs = await Task.Run(() => devices.Listeners(end.Id));
            if (Working && IsVisible) ShowListeners(programs);
        }
        catch (Exception e) { App.Log(e); }
    }

    // ---- Hear yourself ---------------------------------------------------------------------------------------------------

    internal void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_test.State == TestState.Recording) _test.Stop();
        else _test.Record(_prefs.Microphone);
    }

    internal void OnPlayBefore(object sender, RoutedEventArgs e) => Play(TestState.PlayingBefore);
    internal void OnPlayAfter(object sender, RoutedEventArgs e) => Play(TestState.PlayingAfter);

    private void Play(TestState which)
    {
        if (_test.State == which) _test.Stop();
        else _test.Play(which == TestState.PlayingAfter, CurrentSettings());
    }

    private VoiceSettings? _settings;
    private string _settingsOf = "";
    /// <summary>The same object as long as nothing changed, so that a recording isn't processed again for nothing.</summary>
    private VoiceSettings CurrentSettings()
    {
        string now = System.Text.Json.JsonSerializer.Serialize(_prefs);
        if (_settings == null || now != _settingsOf) (_settings, _settingsOf) = (new VoiceSettings(_prefs), now);
        return _settings;
    }

    internal void ShowTest()
    {
        var state = _test.State;
        bool recording = state == TestState.Recording, have = state is TestState.Ready or TestState.PlayingBefore or TestState.PlayingAfter;
        RecordBtn.Content = recording ? "Stop recording" : have ? "Record again" : "Record 8 seconds";
        BeforeBtn.Content = state == TestState.PlayingBefore ? "Stop" : "Play raw recording";
        AfterBtn.Content = state == TestState.PlayingAfter ? "Stop" : "Play with voice changes";
        BeforeBtn.IsEnabled = AfterBtn.IsEnabled = have;
        TestPrivacyBtn.Visibility = _test.Problem == VoiceState.Blocked ? Visibility.Visible : Visibility.Collapsed;
        TestBar.Value = _test.Progress;
        AutomationProperties.SetName(BeforeBtn, state == TestState.PlayingBefore ? "Stop playing" : "Play the recording without processing");
        AutomationProperties.SetName(AfterBtn, state == TestState.PlayingAfter ? "Stop playing" : "Play the recording with processing");
        string? mute = recording ? WhySilent : null;
        bool silent = have && _test.Silent, problem = _test.Problem != null || _test.NoHeadset || mute != null || silent;
        TestText.Say(_test.NoHeadset ? "The headset can't play audio right now. Make sure it's turned on and enabled as a Windows output."
            : _test.Problem switch
            {
                VoiceState.Blocked => "Windows is blocking microphone access. Enable microphone access for desktop apps in Privacy settings.",
                VoiceState.InUse => "Another app has exclusive access to the microphone. Close it and try again.",
                VoiceState.NoMicrophone => _prefs.Microphone == null ? "Headset microphone not found. Make sure the base station is connected via USB." : "The microphone selected under More isn't connected.",
                not null => "The microphone isn't responding. Unplug it, plug it back in, and try again.",
                null when mute != null => $"No audio coming through: {mute}.",
                null when silent => WhySilent is { } why ? $"The recording is silent: {why}." : "The recording is silent. Check your mic volume on the Headset page and the device selected under More.",
                null when recording => "Speak normally, then pause for a second to test background noise.",
                null when state == TestState.PlayingBefore => "Playing your raw microphone.",
                null when state == TestState.PlayingAfter => "Playing what others hear.",
                null when state == TestState.Ready => "Compare raw vs. processed. Adjust settings below and play again.",
                _ => "Record a few sentences, then compare before and after.",
            });
        TestText.Use(TextBlock.ForegroundProperty, problem ? "Warn" : "Fg");
        ShowState();
    }
}

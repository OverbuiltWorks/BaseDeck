using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BaseDeck.Device;

namespace BaseDeck.UI;

/// <summary>The base station's own settings, on the Settings page. Shows what it is given and says what was chosen; sends nothing itself.</summary>
public partial class StationCard : UserControl
{
    private static readonly string[] AwayNames = ["Never", "After 5 minutes", "After 10 minutes", "After 30 minutes"];
    private static readonly string[] DimNames = ["Never", "After 1 minute", "After 5 minutes", "After 10 minutes", "After 15 minutes", "After 30 minutes", "After 60 minutes"];

    private readonly (RadioButton Button, StationSetting Setting, int Value)[] _choices;
    private bool _filling = true;
    private int? _wireless, _wirelessWanted;

    public event Action<StationSetting, int>? Chosen;
    /// <summary>The level of one part of the stream mix; the others are null.</summary>
    public event Action<int?, int?, int?>? MixChosen;
    public event Action<int>? AwayChosen;

    public StationCard()
    {
        InitializeComponent();
        Away.ItemsSource = AwayNames;
        Dim.ItemsSource = DimNames;
        _choices =
        [
            (HomeDetailed, StationSetting.HomeScreen, 0), (HomeSimple, StationSetting.HomeScreen, 1),
            (CallNothing, StationSetting.CallSound, 0), (CallQuieter, StationSetting.CallSound, 1), (CallMute, StationSetting.CallSound, 2),
            (WirelessSpeed, StationSetting.WirelessMode, 0), (WirelessRange, StationSetting.WirelessMode, 1),
            (LineSpeakers, StationSetting.LineOut, 1), (LineStream, StationSetting.LineOut, 2),
        ];
        _filling = false;
    }

    /// <summary>A slider is being held: this is not the moment to write to flash, or to move it.</summary>
    public bool Dragging => new[] { Brightness, MixMain, MixAux, MixMic }.Any(s => s.IsMouseCaptureWithin);

    public void ShowAway(int minutes, string note)
    {
        bool was = _filling;
        _filling = true;
        Away.SelectedIndex = Math.Max(0, Array.IndexOf(ScreenCare.Choices, minutes));
        AwayNote.Say(note);
        _filling = was;
    }

    /// <param name="values">What was read. A setting that isn't in it can't be changed either.</param>
    /// <param name="station">The base station is there and may be written to.</param>
    /// <param name="headset">The headset is on.</param>
    public void Show(IReadOnlyDictionary<StationSetting, int> values, StreamMix? mix, bool station, bool headset)
    {
        bool Usable(StationSetting s) => station && values.ContainsKey(s) && (headset || !StationProtocol.NeedsHeadset(s));
        _filling = true;
        try
        {
            foreach (var (button, setting, value) in _choices)
            {
                button.IsChecked = values.TryGetValue(setting, out int now) && now == value;
                button.IsEnabled = Usable(setting);
            }
            _wireless = values.TryGetValue(StationSetting.WirelessMode, out int w) ? w : null;
            if (!Usable(StationSetting.WirelessMode) || _wireless == _wirelessWanted) StopAsking();
            Dim.SelectedIndex = values.TryGetValue(StationSetting.DimTimer, out int dim) ? dim : -1;
            Dim.IsEnabled = Usable(StationSetting.DimTimer);
            Bluetooth.IsChecked = values.TryGetValue(StationSetting.BluetoothAtPowerUp, out int bt) && bt == 1;
            Bluetooth.IsEnabled = Usable(StationSetting.BluetoothAtPowerUp);
            Brightness.IsEnabled = Usable(StationSetting.Brightness);
            if (!Dragging)
            {
                if (values.TryGetValue(StationSetting.Brightness, out int level)) Brightness.Value = level;
                if (mix != null) (MixMain.Value, MixAux.Value, MixMic.Value) = (mix.Main, mix.Aux, mix.Mic);
            }
            HeadsetNote.Visibility = station && !headset ? Visibility.Visible : Visibility.Collapsed;
            MixPanel.IsEnabled = station && mix != null;
            MixPanel.Visibility = mix != null && LineStream.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ShowLevels();
        }
        finally { _filling = false; }
    }

    private void ShowLevels()
    {
        BrightnessValue.Text = Brightness.IsEnabled ? $"{Brightness.Value:0}" : "";
        MixMainValue.Text = $"{MixMain.Value:0}%";
        MixAuxValue.Text = $"{MixAux.Value:0}%";
        MixMicValue.Text = $"{MixMic.Value:0}%";
    }

    private void OnAway(object sender, SelectionChangedEventArgs e) { if (!_filling && Away.SelectedIndex >= 0) AwayChosen?.Invoke(ScreenCare.Choices[Away.SelectedIndex]); }

    private void OnDim(object sender, SelectionChangedEventArgs e) { if (!_filling && Dim.SelectedIndex >= 0) Chosen?.Invoke(StationSetting.DimTimer, Dim.SelectedIndex); }

    private void OnBluetooth(object sender, RoutedEventArgs e) { if (!_filling) Chosen?.Invoke(StationSetting.BluetoothAtPowerUp, Bluetooth.IsChecked == true ? 1 : 0); }

    private void OnChoice(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        var (_, setting, value) = _choices.First(c => c.Button == sender);
        Chosen?.Invoke(setting, value);
    }

    private void OnBrightness(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_filling) return;
        ShowLevels();
        Chosen?.Invoke(StationSetting.Brightness, (int)Brightness.Value);
    }

    private void OnMix(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_filling) return;
        ShowLevels();
        int v = (int)e.NewValue;
        MixChosen?.Invoke(sender == MixMain ? v : null, sender == MixAux ? v : null, sender == MixMic ? v : null);
    }

    // ---- Wireless mode: asked first, because the headset has to link again ----------------------

    private void OnWireless(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        int wanted = sender == WirelessRange ? 1 : 0;
        ShowWireless(_wireless); // until it is so
        if (wanted == _wireless) { StopAsking(); return; }
        _wirelessWanted = wanted;
        WirelessText.Text = $"Switch to {(wanted == 1 ? "range" : "speed")}? The sound may drop out for a moment.";
        WirelessAsk.Visibility = Visibility.Visible;
        WirelessText.SayAgain();
        WirelessYes.Focus();
        WirelessAsk.BringIntoView();
    }

    private void ShowWireless(int? value)
    {
        _filling = true;
        WirelessSpeed.IsChecked = value == 0;
        WirelessRange.IsChecked = value == 1;
        _filling = false;
    }

    private void OnWirelessYes(object sender, RoutedEventArgs e)
    {
        int? wanted = _wirelessWanted;
        StopAsking();
        if (wanted is int w) { ShowWireless(w); Chosen?.Invoke(StationSetting.WirelessMode, w); }
    }

    private void OnWirelessNo(object sender, RoutedEventArgs e) => StopAsking();

    private void StopAsking()
    {
        if (_wirelessWanted == null) return;
        bool back = WirelessAsk.IsKeyboardFocusWithin;
        _wirelessWanted = null;
        WirelessAsk.Visibility = Visibility.Collapsed;
        if (back) (WirelessRange.IsChecked == true ? WirelessRange : WirelessSpeed).Focus();
    }
}

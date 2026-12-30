using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
using BaseDeck.Device.Models;
using BaseDeck.Presets;

namespace BaseDeck.UI;

/// <summary>What the page about a headset that is only read shows.</summary>
/// <param name="Reading">Null while it isn't plugged in.</param>
/// <param name="CanAskAgain">Offer to read it again: not needed where all of it is read regularly.</param>
/// <param name="CanReport">It is plugged in, even if it can't be read.</param>
internal sealed record ModelView(HeadsetModel Model, HeadsetReading? Reading, string Status, string Dot, IReadOnlyList<HeadsetModel> Others, bool GgRunning, bool CanAskAgain, bool CanReport);

/// <summary>Takes the place of the Headset page for the other models: plain facts, and controls only once their owner has allowed them.</summary>
public partial class ModelPage : UserControl
{
    internal event Action? ReportRequested, AgainRequested;
    private ModelView? _shown;

    public ModelPage() => InitializeComponent();

    internal void Show(ModelView v)
    {
        if (_shown != null && v.Others.SequenceEqual(_shown.Others)) v = v with { Others = _shown.Others }; // lists are only equal to themselves
        if (v == _shown) return;
        if (v.Model != _shown?.Model) Say("");
        _shown = v;
        var (m, f, r) = (v.Model, v.Model.Family, v.Reading);
        bool on = r?.Link == HeadsetLink.On;
        NameText.Text = m.Name;
        Dot.Use(Shape.FillProperty, v.Dot);
        LinkText.Text = v.Status;

        PowerPanel.Children.Clear();
        if (f.Wireless && on) PowerPanel.Children.Add(BatteryBadge.Create("Battery", r!.Battery, r.Power == HeadsetPower.Charging, m.BatteryText(r)));
        if (r?.Spare is int spare)
        {
            if (PowerPanel.Children.Count > 0) PowerPanel.Children.Add(new FrameworkElement { Width = 20 });
            PowerPanel.Children.Add(BatteryBadge.Create("Spare in base station", spare, true, null)); // the slot charges it
        }
        BatteryNote.Text = !f.Wireless || !on ? ""
            : f.Quarters ? "This headset only reports battery in 25% steps."
            : !f.BatteryScaleKnown ? "We haven't confirmed this model's battery scale yet, so no percentage is shown. A test report from an owner will help verify it." : "";
        Collapse(BatteryNote, BatteryNote.Text.Length == 0);

        // The curve below has the EQ's name on it.
        var rows = r == null ? [] : m.Rows(r).Where(row => row.Label != "EQ" || r.Eq == null).ToList();
        if (r?.Firmware != null) rows.Add(("Firmware", r.Firmware));
        if (r != null && f.Queries.Length == 0) rows.Add(("Settings", "This headset doesn't report its settings."));
        // A long list goes into two columns, which end up below each other in a narrow window.
        Facts.Children.Clear();
        foreach (var part in rows.Count > 10 ? rows.Chunk((rows.Count + 1) / 2) : [rows.ToArray()])
        {
            var column = new Grid { Width = rows.Count > 10 ? 266 : double.NaN };
            column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rows.Count > 10 ? 148 : 170) });
            column.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var (label, text) in part)
            {
                int row = column.RowDefinitions.Count;
                column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var name = new TextBlock { Text = label, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 6, 0) };
                name.Use(TextBlock.ForegroundProperty, "Dim");
                var value = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 10, 0) };
                if (label == "Microphone" && r!.MicMuted == true) value.Use(TextBlock.ForegroundProperty, "Warn");
                Grid.SetRow(name, row); Grid.SetRow(value, row); Grid.SetColumn(value, 1);
                column.Children.Add(name);
                column.Children.Add(value);
            }
            Facts.Children.Add(column);
        }
        Collapse(Facts, rows.Count == 0);

        Collapse(EqCard, r?.Eq == null);
        if (r?.Eq is { } curve)
        {
            EqTitle.Text = r.EqName == null ? "EQ on the headset" : $"EQ on the headset: {r.EqName}";
            Graph.Show(curve);
        }

        // The volume of the wireless base station can't be changed by Windows; nobody has said yet how it is with its relatives.
        VolumeText.Text = f.Plug == "base station" ? "Adjust volume with the headset dial. We haven't confirmed yet whether Windows volume controls work with this model, so please mention that in your test report."
            : "Controlled by Windows volume.";
        Collapse(GgText, !v.GgRunning);
        ShowMode();
        OthersText.Text = v.Others.Count == 0 ? "" : $"Also plugged in: {string.Join(", ", v.Others.Select(o => o.Name).Distinct())}. BaseDeck shows one headset at a time. " +
            $"Unplug the {m.Name}'s {f.Plug} to view the other.";
        Collapse(OthersText, v.Others.Count == 0);

        Collapse(HelpCard, !v.CanReport);
        Collapse(AgainBtn, !v.CanAskAgain);
        AgainNote.Text = !v.CanAskAgain ? "" : f.Poll == null ? "Some owners noticed audio crackling when polling this headset, so BaseDeck only queries it on connect and listens for device updates afterward."
            : f.ReadsOnce && r?.Link != null ? "Battery updates automatically. Click Refresh after changing EQ or settings in another app." : "";
        Collapse(AgainNote, AgainNote.Text.Length == 0);
    }

    // ---- Experimental writes ---------------------------------------------------------------------

    internal event Action<WriteControl, int>? ChangeRequested;
    internal event Action<EqPreset>? EqRequested;
    internal event Action? SaveRequested;

    private readonly Dictionary<byte, (WriteControl Control, ComboBox Box)> _writes = new();
    private ComboBox? _eqBox;
    private (HeadsetModel Model, IReadOnlyList<EqPreset> Presets)? _writesFor;
    private bool _writing, _filling;

    internal ComboBox? WriteBox(byte opcode) => _writes.TryGetValue(opcode, out var w) ? w.Box : null;
    internal ComboBox? EqBox => _eqBox;

    private void ShowMode()
    {
        ModeTitle.Text = _writing ? "Experimental writes are on" : "Read-only for now";
        ModeText.Text = _writing ? "You turned on write commands that nobody has confirmed on this model yet. BaseDeck goes back to read-only if the headset answers unexpectedly. You can turn this off in Settings."
            : "BaseDeck only reads from this headset until an owner tests write commands on real hardware. Nothing on it is changed. If you'd like to help test them, turn on experimental writes in Settings.";
        GgText.Text = _writing ? "SteelSeries GG is running too, so it may overwrite what you change here. Quit GG while you test."
            : "SteelSeries GG is running too. That's fine in read-only mode since BaseDeck doesn't write to the headset.";
    }

    /// <param name="on">Commands may go out. Otherwise there is nothing to choose.</param>
    internal void ShowWrites(HeadsetModel m, bool on, ReadOnlyHeadset? h, IReadOnlyList<EqPreset> presets)
    {
        if (_writing != on) { _writing = on; SayWrite(""); }
        ShowMode();
        Collapse(WriteCard, !on);
        if (!on) { ClearWrites(); return; }
        if (_writesFor is not { } made || made.Model != m || !ReferenceEquals(made.Presets, presets)) BuildWrites(m, presets);
        bool there = h?.Reading.Link == HeadsetLink.On;
        _filling = true;
        foreach (var (opcode, (control, box)) in _writes)
        {
            box.IsEnabled = there;
            // What isn't told stays as it was chosen here.
            if (!box.IsDropDownOpen && h != null && h.Reading.Values.TryGetValue(opcode, out int now)) box.SelectedIndex = Array.IndexOf(control.Values, now);
        }
        _filling = false;
        if (_eqBox != null) _eqBox.IsEnabled = there;
        SaveBtn.IsEnabled = there;
    }

    private void ClearWrites()
    {
        if (_writesFor == null) return;
        _writesFor = null;
        _writes.Clear();
        _eqBox = null;
        WriteRows.Children.Clear();
        WriteRows.RowDefinitions.Clear();
    }

    private void BuildWrites(HeadsetModel m, IReadOnlyList<EqPreset> presets)
    {
        ClearWrites();
        _writesFor = (m, presets);
        ComboBox Row(string label, IEnumerable<string> choices)
        {
            int row = WriteRows.RowDefinitions.Count;
            WriteRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 8) };
            var box = new ComboBox { ItemsSource = choices.ToList(), Margin = new Thickness(0, 0, 0, 8), MinHeight = 28 };
            AutomationProperties.SetName(box, label);
            Grid.SetRow(name, row); Grid.SetRow(box, row); Grid.SetColumn(box, 1);
            WriteRows.Children.Add(name);
            WriteRows.Children.Add(box);
            return box;
        }
        if (m.Family.CanWriteEq)
        {
            var box = _eqBox = Row("EQ preset", presets.Select(p => p.Name).Prepend("Choose a preset…"));
            box.SelectedIndex = 0;
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex > 0) EqRequested?.Invoke(presets[box.SelectedIndex - 1]); };
        }
        foreach (var c in m.Controls)
        {
            var box = Row(c.Label, c.Values.Select(c.Text));
            box.SelectionChanged += (_, _) => { if (!_filling && box.SelectedIndex >= 0) ChangeRequested?.Invoke(c, c.Values[box.SelectedIndex]); };
            _writes[c.Opcode] = (c, box);
        }
        Collapse(SaveBtn, !m.Family.CanSave);
    }

    internal void SayWrite(string text)
    {
        Collapse(WriteStatus, text.Length == 0);
        WriteStatus.Text = text;
        WriteStatus.SayAgain();
    }

    private void OnSave(object sender, RoutedEventArgs e) => SaveRequested?.Invoke();

    internal void FocusPrimary(Control fallback)
    {
        if (ReportBtn.IsVisible && ReportBtn.Focus()) return;
        if (AgainBtn.IsVisible && AgainBtn.Focus()) return;
        fallback.Focus();
    }

    internal void Say(string text)
    {
        Collapse(ReportStatus, text.Length == 0);
        ReportStatus.Text = text;
        ReportStatus.SayAgain();
    }

    private static void Collapse(FrameworkElement e, bool hide) => e.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;

    private void OnReport(object sender, RoutedEventArgs e) => ReportRequested?.Invoke();
    private void OnAgain(object sender, RoutedEventArgs e) => AgainRequested?.Invoke();
}

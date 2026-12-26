using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using BaseDeck.Device.Models;

namespace BaseDeck.UI;

/// <summary>What the page about a headset that is only read shows.</summary>
/// <param name="Reading">Null while it isn't plugged in.</param>
/// <param name="CanAskAgain">Offer to read it again: not needed where all of it is read regularly.</param>
/// <param name="CanReport">It is plugged in, even if it can't be read.</param>
internal sealed record ModelView(HeadsetModel Model, HeadsetReading? Reading, string Status, string Dot, IReadOnlyList<HeadsetModel> Others, bool GgRunning, bool CanAskAgain, bool CanReport);

/// <summary>Takes the place of the Headset page for models that are only read: plain facts, no controls.</summary>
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
            PowerPanel.Children.Add(BatteryBadge.Create("Spare in the base station", spare, true, null)); // the slot charges it
        }
        BatteryNote.Text = !f.Wireless || !on ? ""
            : f.Quarters ? "This headset reports its battery in quarters only."
            : !f.BatteryScaleKnown ? "It isn't known yet how this version counts its battery, so no number is shown. A test report from an owner would settle it." : "";
        Collapse(BatteryNote, BatteryNote.Text.Length == 0);

        // The curve below has the EQ's name on it.
        var rows = r == null ? [] : m.Rows(r).Where(row => row.Label != "EQ" || r.Eq == null).ToList();
        if (r?.Firmware != null) rows.Add(("Firmware", r.Firmware));
        if (r != null && f.Queries.Length == 0) rows.Add(("Settings", "This headset doesn't tell its settings."));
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
        VolumeText.Text = f.Plug == "base station" ? "Change its volume with its own dial. It isn't known yet whether Windows' volume control works with it too: please add that to the test report."
            : "Windows' own volume control changes its volume.";
        Collapse(GgText, !v.GgRunning);
        OthersText.Text = v.Others.Count == 0 ? "" : $"Also plugged in: {string.Join(", ", v.Others.Select(o => o.Name).Distinct())}. BaseDeck shows one headset at a time. " +
            $"To see the other one, unplug the {f.Plug} of the {m.Name}.";
        Collapse(OthersText, v.Others.Count == 0);

        Collapse(HelpCard, !v.CanReport);
        Collapse(AgainBtn, !v.CanAskAgain);
        AgainNote.Text = !v.CanAskAgain ? "" : f.Poll == null ? "Some owners heard a crackle whenever this headset was asked something. So BaseDeck asks when it connects, and then waits for what the headset reports by itself."
            : f.ReadsOnce && r?.Link != null ? "The battery is kept up to date automatically. Click Refresh after changing the EQ or a setting in another app." : "";
        Collapse(AgainNote, AgainNote.Text.Length == 0);
    }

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

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BaseDeck.UI;

/// <summary>Battery icon (fill = level, bolt while charging) with a "Headset 75%" label.</summary>
internal static class BatteryBadge
{
    public static FrameworkElement Create(string label, int? percent, bool charging, string? stateText)
    {
        string line = percent == null ? "Dim" : "Fg";
        string fill = percent switch
        {
            null => "Dim",
            <= 15 => "Bad",
            <= 30 => "Warn",
            _ => "Good",
        };
        static T With<T>(T e, params (DependencyProperty Property, string Key)[] colours) where T : FrameworkElement
        {
            foreach (var (p, k) in colours) e.Use(p, k);
            return e;
        }

        const double w = 22, h = 11;
        var icon = new Canvas { Width = w + 3, Height = h, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        icon.Children.Add(With(new Rectangle { Width = w, Height = h, RadiusX = 2.5, RadiusY = 2.5, StrokeThickness = 1.2 }, (Shape.StrokeProperty, line)));
        double level = Math.Clamp((percent ?? 0) / 100.0, 0, 1);
        var bar = With(new Rectangle { Width = Math.Max(0, (w - 4) * level), Height = h - 4, RadiusX = 1, RadiusY = 1 }, (Shape.FillProperty, fill));
        Canvas.SetLeft(bar, 2); Canvas.SetTop(bar, 2);
        icon.Children.Add(bar);
        var nub = With(new Rectangle { Width = 2, Height = 5 }, (Shape.FillProperty, line));
        Canvas.SetLeft(nub, w + 0.5); Canvas.SetTop(nub, (h - 5) / 2);
        icon.Children.Add(nub);
        if (charging)
        {
            // Lightning bolt centred on the battery, outlined so it reads over the fill.
            var bolt = With(new Path { Data = Geometry.Parse("M 12.5,0.5 L 6.5,6 L 10.5,6 L 9,10.5 L 15.5,4.8 L 11.5,4.8 Z"), StrokeThickness = 0.8 },
                (Shape.FillProperty, Theme.HighContrast ? "Panel" : "Knob"), (Shape.StrokeProperty, "Panel"));
            icon.Children.Add(bolt);
        }

        var text = With(new TextBlock
        {
            Text = string.IsNullOrEmpty(label) ? stateText ?? $"{percent}%" : $"{label} {stateText ?? $"{percent}%"}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
        }, (TextBlock.ForegroundProperty, line));
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(icon);
        panel.Children.Add(text);
        panel.ToolTip = charging ? $"{(label.Length > 0 ? label : "Headset")} battery charging" : $"{(label.Length > 0 ? label : "Headset")} battery";
        return panel;
    }
}

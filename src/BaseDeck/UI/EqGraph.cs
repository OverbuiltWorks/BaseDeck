using System.Globalization;
using System.Windows;
using System.Windows.Media;
using BaseDeck.Eq;

namespace BaseDeck.UI;

/// <summary>Frequency-response plot: the preset's target curve (dashed) and what the hardware will play (solid).</summary>
public sealed class EqGraph : FrameworkElement
{
    private const double MinF = 20, MaxF = 20000, RangeDb = 12;
    private static readonly double[] GridF = { 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };

    private IReadOnlyList<ParametricBand>? _target;
    private double[] _gains = new double[HardwareEq.BandCount];
    private IReadOnlyList<ParametricBand>? _bands; // instead of the gains, on headsets with a parametric EQ

    public void Show(IReadOnlyList<ParametricBand> onHeadset)
    {
        _bands = onHeadset;
        InvalidateVisual();
    }

    private double Response(double f) => _bands != null ? Biquad.SumDb(_bands, f) : HardwareEq.ResponseDb(_gains, f);

    public void Set(IReadOnlyList<ParametricBand>? target, double[] gains)
    {
        _target = target;
        _gains = (double[])gains.Clone();
        InvalidateVisual();
    }

    public EqGraph()
    {
        Loaded += (_, _) => Theme.Changed += InvalidateVisual;
        Unloaded += (_, _) => Theme.Changed -= InvalidateVisual;
    }

    private Brush Colour(string key) => (Brush)FindResource(key);

    private Pen Line(string key, double width, bool dashed = false)
    {
        var p = new Pen(Colour(key), width);
        if (dashed) p.DashStyle = new DashStyle([3, 2], 0);
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 50 || h < 50) return;
        const double padL = 34, padB = 18, padT = 8, padR = 8;
        var plot = new Rect(padL, padT, w - padL - padR, h - padT - padB);
        Pen GridPen = Line("GraphGrid", 1), ZeroPen = Line("GraphZero", 1);
        var Text = Colour("GraphText");
        dc.DrawRoundedRectangle(Colour("GraphBg"), Theme.HighContrast ? Line("Edge", 1) : null, new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);

        double X(double f) => plot.Left + plot.Width * (Math.Log10(f / MinF) / Math.Log10(MaxF / MinF));
        double Y(double db) => plot.Top + plot.Height * (0.5 - Math.Clamp(db, -RangeDb, RangeDb) / (2 * RangeDb));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double free = double.NegativeInfinity; // labels that would touch the one before are left out
        foreach (var f in GridF)
        {
            dc.DrawLine(GridPen, new Point(X(f), plot.Top), new Point(X(f), plot.Bottom));
            var label = f >= 1000 ? $"{f / 1000:0}k" : $"{f:0}";
            var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Text, dpi);
            double x = Math.Clamp(X(f) - ft.Width / 2, plot.Left, plot.Right - ft.Width);
            if (x < free) continue;
            free = x + ft.Width + 6;
            dc.DrawText(ft, new Point(x, plot.Bottom + 2));
        }
        for (int db = -12; db <= 12; db += 6)
        {
            dc.DrawLine(db == 0 ? ZeroPen : GridPen, new Point(plot.Left, Y(db)), new Point(plot.Right, Y(db)));
            if (plot.Height < 60 && db % 12 != 0) continue;
            var ft = new FormattedText($"{db:+0;-0;0}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Text, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, Y(db) - ft.Height / 2));
        }

        var freqs = HardwareEq.AnalysisFrequencies(220);

        // Hardware response, filled to 0 dB.
        var hw = new StreamGeometry();
        using (var g = hw.Open())
        {
            g.BeginFigure(new Point(X(freqs[0]), Y(0)), true, true);
            foreach (var f in freqs) g.LineTo(new Point(X(f), Y(Response(f))), true, true);
            g.LineTo(new Point(X(freqs[^1]), Y(0)), true, true);
        }
        hw.Freeze();
        dc.DrawGeometry(Colour("GraphFill"), null, hw);
        DrawCurve(dc, freqs, Response, X, Y, Line("Accent", 2.2));

        if (_target != null && _target.Count > 0)
            DrawCurve(dc, freqs, f => Biquad.SumDb(_target, f), X, Y, Line("Warn", 1.6, dashed: true));
    }

    private static void DrawCurve(DrawingContext dc, double[] freqs, Func<double, double> db, Func<double, double> X, Func<double, double> Y, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(X(freqs[0]), Y(db(freqs[0]))), false, false);
            for (int i = 1; i < freqs.Length; i++) g.LineTo(new Point(X(freqs[i]), Y(db(freqs[i]))), true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}

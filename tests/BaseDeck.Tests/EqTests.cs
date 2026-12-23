using BaseDeck.Eq;

namespace BaseDeck.Tests;

internal static class EqTests
{
    [Test] static void UndoAndRedoStepThroughChanges()
    {
        var h = new UI.EqHistory();
        static UI.EqMoment M(double g) => new([g], null, $"{g}");
        h.Before(M(0));                                                       // chose a preset: 0 -> 1
        for (int i = 0; i < 20; i++) h.Before(M(1 + i), band: 3, tick: 5000 + i * 50); // one drag: 1 -> 21
        h.Before(M(21), band: 4, tick: 6000);                                 // another slider: -> 22
        Check.Equal("21", h.Undo(M(22))!.Title);
        Check.Equal("1", h.Undo(M(21))!.Title, "a drag is one step");
        Check.Equal("21", h.Redo(M(1))!.Title);
        Check.Equal("1", h.Undo(M(21))!.Title);
        Check.Equal("0", h.Undo(M(1))!.Title);
        Check.True(h.Undo(M(0)) == null && !h.CanUndo && h.CanRedo, "at the start");
        h.Before(M(0));
        Check.True(!h.CanRedo, "a new change ends redo");
        for (int i = 0; i < 200; i++) h.Before(M(i));
        int steps = 0;
        while (h.Undo(M(0)) != null) steps++;
        Check.Equal(50, steps, "steps kept");
    }

    private static ParametricBand Peak(double f, double g, double q = 1) => new(FilterType.Peaking, f, g, q);

    [Test] static void PeakingFilterHasItsGainAtTheCentreAndNoneFarAway()
    {
        foreach (var g in new[] { -12.0, -3, 0.5, 6, 12 })
        {
            Check.Near(g, Biquad.MagnitudeDb(Peak(1000, g, 1.4), 1000), 0.01, $"{g} dB at centre");
            Check.Near(0, Biquad.MagnitudeDb(Peak(1000, g, 1.4), 20), 0.1, "far below");
        }
    }

    [Test] static void ShelvesReachFullGainOnTheirSideAndHalfAtTheCorner()
    {
        var low = new ParametricBand(FilterType.LowShelf, 200, 6, 0.707);
        Check.Near(6, Biquad.MagnitudeDb(low, 20), 0.15, "low shelf, low side");
        Check.Near(3, Biquad.MagnitudeDb(low, 200), 0.05, "low shelf, corner");
        Check.Near(0, Biquad.MagnitudeDb(low, 5000), 0.05, "low shelf, high side");
        var high = new ParametricBand(FilterType.HighShelf, 2000, -8, 0.707);
        Check.Near(-8, Biquad.MagnitudeDb(high, 18000), 0.15, "high shelf, high side");
        Check.Near(-4, Biquad.MagnitudeDb(high, 2000), 0.05, "high shelf, corner");
        Check.Near(0, Biquad.MagnitudeDb(high, 50), 0.05, "high shelf, low side");
    }

    [Test] static void PassFiltersFallThreeDbAtTheCornerAndTwelvePerOctave()
    {
        var lp = new ParametricBand(FilterType.LowPass, 500, 0, Math.Sqrt(0.5));
        Check.Near(-3.01, Biquad.MagnitudeDb(lp, 500), 0.02, "low pass corner");
        Check.Near(-12, Biquad.MagnitudeDb(lp, 4000) - Biquad.MagnitudeDb(lp, 2000), 0.7, "low pass slope");
        var hp = new ParametricBand(FilterType.HighPass, 500, 0, Math.Sqrt(0.5));
        Check.Near(-3.01, Biquad.MagnitudeDb(hp, 500), 0.02, "high pass corner");
        Check.Near(12, Biquad.MagnitudeDb(hp, 100) - Biquad.MagnitudeDb(hp, 50), 0.5, "high pass slope");
    }

    [Test] static void NotchAllPassAndBandPass()
    {
        Check.True(Biquad.MagnitudeDb(new(FilterType.Notch, 1000, 0, 2), 1000) < -60, "a notch is deep");
        Check.Near(0, Biquad.MagnitudeDb(new(FilterType.AllPass, 1000, 0, 2), 700), 1e-6, "all-pass");
        Check.Near(0, Biquad.MagnitudeDb(new(FilterType.BandPass0dB, 1000, 0, 2), 1000), 1e-6, "0 dB band-pass");
        Check.Near(20 * Math.Log10(2), Biquad.MagnitudeDb(new(FilterType.BandPassPeakQ, 1000, 0, 2), 1000), 1e-6, "Q band-pass");
        Check.Equal(0.0, Biquad.MagnitudeDb(Peak(1000, 12) with { Enabled = false }, 1000), "disabled band");
    }

    [Test] static void ResponseStaysFiniteForAbsurdFilters()
    {
        foreach (var type in Enum.GetValues<FilterType>())
            foreach (var (f, g, q) in new[] { (0.0, 0.0, 0.0), (1e9, 1e6, 1e9), (-5, -1e6, -1), (24000, 40, 0.001) })
                foreach (var at in new[] { 20.0, 1000, 20000 })
                    Check.True(double.IsFinite(Biquad.MagnitudeDb(new(type, f, g, q), at)), $"{type} {f} {g} {q} at {at}");
    }

    [Test] static void WireValuesRoundTripAndStayInRange()
    {
        Check.Equal((byte)20, HardwareEq.Encode(0));
        Check.Equal((byte)0, HardwareEq.Encode(-10));
        Check.Equal((byte)40, HardwareEq.Encode(10));
        for (int v = 0; v <= 40; v++) Check.Equal((byte)v, HardwareEq.Encode(HardwareEq.Decode((byte)v)), $"wire value {v}");
        foreach (var odd in new[] { 1e9, -1e9, double.PositiveInfinity, double.NegativeInfinity }) Check.True(HardwareEq.Encode(odd) <= 40, $"{odd}");
        Check.Equal((byte)20, HardwareEq.Encode(double.NaN), "NaN means no change");
        Check.Equal((byte)20, HardwareEq.Encode(double.PositiveInfinity), "infinity is not a loud boost");
    }

    [Test] static void FitFindsACurveTheHardwareCanPlay()
    {
        double[] gains = [3, 2, 0, -1.5, -2, 0, 1, 2.5, 0, -3];
        var fit = HardwareEq.Fit(HardwareEq.AsBands(gains));
        for (int i = 0; i < 10; i++) Check.Near(gains[i], fit[i], 0.5, $"band {HardwareEq.Labels[i]}");
        Check.True(HardwareEq.RmsError(fit, HardwareEq.AsBands(gains)) < 0.15, "tiny error");
    }

    [Test] static void FitIsOnTheGridAndCloseForTypicalPresets()
    {
        ParametricBand[] target = [new(FilterType.LowShelf, 90, 4, 0.7), Peak(300, -3, 1.2), Peak(2800, 3.5, 1.5), Peak(6000, -2.5, 3), new(FilterType.HighShelf, 9000, 2, 0.7)];
        var fit = HardwareEq.Fit(target);
        foreach (var g in fit) { Check.Equal(HardwareEq.Quantize(g), g, "grid"); Check.True(g is >= -10 and <= 10, "range"); }
        Check.True(HardwareEq.RmsError(fit, target) < 1, $"RMS {HardwareEq.RmsError(fit, target):0.00}");
        Check.True(HardwareEq.Fit([]).All(g => g == 0), "nothing in, flat out");
        Check.True(HardwareEq.Fit([Peak(1000, 1e6, 0.1)]).All(g => double.IsFinite(g) && Math.Abs(g) <= 10), "an absurd target stays in range");
    }
}

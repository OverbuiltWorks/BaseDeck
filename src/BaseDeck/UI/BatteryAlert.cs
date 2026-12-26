namespace BaseDeck.UI;

/// <summary>Decides when to say that the headset's battery is low: once at 25 % and once at 12 %, until it is charged or swapped.</summary>
internal sealed class BatteryAlert
{
    private int _said = 100;

    /// <summary>Text to show, or null.</summary>
    /// <param name="amount">How to say what is left, for headsets that don't know it to the percent.</param>
    /// <param name="swappable">Its battery can be swapped for a charged one.</param>
    public string? Check(int battery, int? spare, bool online, bool charging, string? amount = null, bool swappable = true)
    {
        if (!online) return null;
        if (charging || battery > 37) { _said = 100; return null; }
        int mark = battery <= 13 ? 13 : battery <= 25 ? 25 : 100;
        if (mark >= _said) return null;
        _said = mark;
        string what = battery == 0 && amount != null ? "Battery is nearly empty." : $"{amount ?? $"{battery}%"} left.";
        what = char.ToUpperInvariant(what[0]) + what[1..];
        if (!swappable) return $"{what} Plug in the headset's USB-C cable.";
        return spare is >= 50 ? $"{what} Your spare battery in the base station is at {spare}% if you want to swap it." : $"{what} Plug in the USB-C cable or charge a spare battery.";
    }
}

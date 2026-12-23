using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BaseDeck.UI;

/// <summary>For the keyboard and for fingers.</summary>
internal static class Reach
{
    /// <summary>
    /// Switch a button on or off. One that is off can't have the keyboard, which would be left without a place on the page:
    /// it goes on to a neighbour first, or, when that is off too, to whatever comes next.
    /// </summary>
    public static void Switch(this Button b, bool on, Control neighbour)
    {
        if (!on && b.IsKeyboardFocused && !neighbour.Focus()) b.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        b.IsEnabled = on;
    }

    /// <summary>An upright slider on a page that scrolls: a finger on it moves the slider, as the mouse does, and not the page.</summary>
    public static void KeepFinger(this Slider s)
    {
        s.IsManipulationEnabled = true;
        s.ManipulationStarting += (_, e) => { e.Cancel(); e.Handled = true; };
    }
}

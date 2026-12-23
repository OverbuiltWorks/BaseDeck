using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BaseDeck.UI;

/// <summary>
/// Windows lets the mouse wheel change a closed drop-down list that has the focus. Whoever scrolls a page over one
/// would change what was chosen, so everywhere in this app the page scrolls instead.
/// </summary>
internal static class DropDowns
{
    static DropDowns() => EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

    /// <summary>Once per process, however often it is called.</summary>
    public static void Start() { }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var list = (ComboBox)sender;
        if (list.IsDropDownOpen || e.Handled) return;
        e.Handled = true;
        (list.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BaseDeck.UI;

// The pages at the top of the window. Each feature page has its own partial class file, with a Start and a Stop.
public partial class MainWindow
{
    private (RadioButton Tab, FrameworkElement Page)[] Pages =>
        [(TabHeadset, _shownModel == null ? PageHeadset : PageModel), (TabMix, PageMix), (TabGames, PageGames), (TabMic, PageMic), (TabSettings, PageSettings)];

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (PageSettings == null) return; // still being built
        if (_welcome != null) return; // it shows the right page when it ends
        foreach (var (tab, page) in Pages) page.Visibility = tab == sender ? Visibility.Visible : Visibility.Collapsed;
        PageShown?.Invoke();
    }

    /// <summary>Another page is shown: pages that follow something live only do so while they are visible.</summary>
    private event Action? PageShown;

    internal void ShowPage(RadioButton tab) => tab.IsChecked = true;

    /// <summary>Over a list that is at its end the wheel moves the page around it, which Windows doesn't do by itself.</summary>
    private void OnHeadsetWheel(object sender, MouseWheelEventArgs e)
    {
        if (HeadsetScroll.ScrollableHeight <= 0) return;
        for (var o = e.OriginalSource as DependencyObject; o != null && o != HeadsetScroll; o = o is Visual ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o))
            if (o is ScrollViewer s && (e.Delta < 0 ? s.VerticalOffset < s.ScrollableHeight - 0.5 : s.VerticalOffset > 0)) return;
        e.Handled = true;
        HeadsetScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    private void FocusTab() => Pages.FirstOrDefault(p => p.Tab.IsChecked == true).Tab?.Focus();

    /// <summary>After the window's own start: before the headset is there, and whether or not it ever will be.</summary>
    private void StartPages()
    {
        StartMix();
        StartGames();
        StartMic();
        StartStation();
        StartHotkeys();
        Spatial.Start(_services);
    }

    private void StopPages()
    {
        StopHotkeys();
        StopStation();
        StopGames();
    }

    private void StopSoundPages()
    {
        Spatial.Stop();
        StopMic();
        StopMix();
    }
}

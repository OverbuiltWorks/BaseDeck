using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace BaseDeck.UI;

/// <summary>What a screen reader is told: WPF doesn't say by itself that a text marked as live (AutomationProperties.LiveSetting) has changed.</summary>
internal static class Speech
{
    /// <summary>For the tests, on the window's thread.</summary>
    internal static event Action<string>? Said;

    /// <summary>Show a text and say it, unless it is there already.</summary>
    public static void Say(this TextBlock t, string text)
    {
        if (t.Text == text) return;
        t.Text = text;
        t.SayAgain();
    }

    /// <summary>Say what stands there, also when it is the same as before: the answer to a click, or a question.</summary>
    public static void SayAgain(this TextBlock t)
    {
        if (t.Text.Length == 0 || !t.IsVisible) return;
        Said?.Invoke(t.Text);
        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        t.UpdateLayout(); // one that has just appeared counts as off the screen until then
        UIElementAutomationPeer.CreatePeerForElement(t)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}

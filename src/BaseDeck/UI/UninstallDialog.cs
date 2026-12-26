using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BaseDeck.Install;

namespace BaseDeck.UI;

/// <summary>Asks to uninstall BaseDeck with a safe default (Cancel/Esc) and an opt-in checkbox for deleting user data.</summary>
internal sealed class UninstallDialog : Window
{
    internal readonly CheckBox DeleteDataCheck = new()
    {
        Content = "Also delete my presets, settings, and headset backup",
        IsChecked = false,
        Margin = new(0, 14, 0, 0),
    };
    internal readonly TextBlock DataNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new(26, 4, 0, 0) };
    internal readonly Button UninstallBtn = new() { Content = "Uninstall", IsDefault = false };
    internal readonly Button CancelBtn = new() { IsDefault = true, IsCancel = true };

    private readonly string _dataFolder;

    public bool DeleteData => DeleteDataCheck.IsChecked == true;

    public UninstallDialog(SetupPlaces places)
    {
        _dataFolder = places.Data;
        AutomationProperties.SetLiveSetting(DataNote, AutomationLiveSetting.Polite);
        AutomationProperties.SetHelpText(CancelBtn, "Cancel uninstall and keep BaseDeck installed.");
        DeleteDataCheck.Checked += (_, _) => UpdateNote();
        DeleteDataCheck.Unchecked += (_, _) => UpdateNote();

        var intro = new TextBlock
        {
            Text = "BaseDeck will be removed from this PC. Your headset keeps its current settings.",
            TextWrapping = TextWrapping.Wrap,
        };
        var body = new StackPanel { Width = 440 };
        body.Children.Add(intro);
        body.Children.Add(DeleteDataCheck);
        body.Children.Add(DataNote);

        Prompt.Build(this, $"Uninstall {AppEnv.Title}", UninstallBtn, CancelBtn, body);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        UpdateNote();
        Loaded += (_, _) => CancelBtn.Focus();
    }

    private void UpdateNote()
    {
        bool delete = DeleteData;
        DataNote.Style = delete ? null : (Style)FindResource("Caption");
        DataNote.Use(TextBlock.ForegroundProperty, delete ? "Warn" : "Dim");
        DataNote.Say(delete
            ? $"Permanently deletes everything in {_dataFolder}. This cannot be undone."
            : $"Your presets, settings, and headset backup in {_dataFolder} will be kept if you reinstall later.");
    }
}

using System.Windows;
using BaseDeck.Device.Models;
using BaseDeck.Presets;

namespace BaseDeck.UI;

// Experimental writes to the headsets nobody has tried them on: only for a model whose owner has switched them on under Settings, only
// after its settings are in a file, and only until the first answer that isn't as expected.
public partial class MainWindow
{
    private readonly Dictionary<byte, (WriteControl Control, int Value)> _writesWanted = new();
    private EqPreset? _writesEq;
    private LatestWriter? _modelWriter;
    private ReadOnlyHeadset? _writesTried; // allowed on this connection already, or refused
    private bool _restoringModel;

    // For the tests.
    internal ReadOnlyHeadset? ConnectedModel => _model;
    internal HeadsetReading? ModelReading => _model?.Reading;

    private bool WritesChosen(HeadsetModel m) => _settings.ExperimentalWrites.Contains($"{m.Id:X4}");

    private void ChooseWrites(HeadsetModel m, bool on)
    {
        _settings.ExperimentalWrites.RemoveAll(id => id == $"{m.Id:X4}");
        if (on) _settings.ExperimentalWrites.Add($"{m.Id:X4}");
        _settings.Save();
    }

    private async void OnWritesToggle(object sender, RoutedEventArgs e)
    {
        if (!_loading && _shownModel is { } m) await SwitchWritesAsync(m, WritesCheck.IsChecked == true);
    }

    internal async Task SwitchWritesAsync(HeadsetModel m, bool on)
    {
        ChooseWrites(m, on);
        Notices.Remove("writes");
        SayWrites("");
        _writesWanted.Clear();
        _writesEq = null;
        if (_model is { } h && h.Model == m)
        {
            if (!on) h.ForbidWrites();
            if (m.Family.Queries.Length == 0)
            {
                // It isn't open while it is only read, so this takes another connection.
                LeaveModel();
                ShowConnection("Warn", "Reconnecting…");
                await ConnectAsync();
                return;
            }
            _writesTried = null;
        }
        ShowModel(); // also allows it, once the headset has answered
    }

    /// <summary>The owner has chosen it, now or some time ago, and the headset is there and answers.</summary>
    private async void AllowWritesSoon(ReadOnlyHeadset h)
    {
        if (_writesTried == h || h.WritesOn || !WritesChosen(h.Model) || !h.Answered || h.Gone) return;
        if (h.Model.Family.Queries.Length > 0 && !_modelAsked) return; // still being read for the first time
        _writesTried = h;
        SayWrites("Backing up its settings…");
        string? why;
        try { why = await h.AllowWritesAsync(); }
        catch (Exception e) { LogUnlessGone(e); why = h.Gone ? "it was unplugged" : e.Message.TrimEnd('.'); }
        if (_exiting || _model != h || h.Gone) return;
        if (!WritesChosen(h.Model)) { h.ForbidWrites(); return; } // switched off again meanwhile
        if (why != null) { BackToReadOnly(h.Model, why); return; }
        SayWrites("On. " + (!h.Model.Family.CanReportSettings ? "This model can't report its settings, so there is no backup to restore."
            : h.Reading.Link == HeadsetLink.On ? $"Its original settings were backed up on {h.Backup!.Taken:MMMM d, yyyy}."
            : "Its settings are backed up once the headset is on, before anything is changed."));
        ShowModel();
    }

    private void OnWritesStopped(ReadOnlyHeadset h, string why)
    {
        if (_exiting) return;
        if (_model == h) BackToReadOnly(h.Model, why);
        else ChooseWrites(h.Model, false); // unplugged right after it: still not to be tried again unasked
    }

    /// <summary>Not only until the next start: whoever wants to try again says so.</summary>
    private void BackToReadOnly(HeadsetModel m, string why)
    {
        ChooseWrites(m, false);
        _writesWanted.Clear();
        _writesEq = null;
        SayWrites($"Turned off because {why}.");
        Notices.Show("writes", NoticeKind.Warning, $"Experimental writes are off again and the {m.Name} is read-only because {why}. " +
            "Please copy a test report from the Headset page and open an issue on GitHub so this can be fixed.", ("OK", () => Notices.Remove("writes")));
        ShowModel();
    }

    private void SayWrites(string text)
    {
        WritesStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WritesStatus.Say(text);
    }

    /// <summary>The switch under Settings, and the controls on the Headset page.</summary>
    private void ShowWrites()
    {
        var m = _shownModel;
        WritesCard.Visibility = m != null && (m.Controls.Count > 0 || m.Family.CanWriteEq) ? Visibility.Visible : Visibility.Collapsed;
        if (m == null) { SayWrites(""); return; }
        bool chosen = WritesChosen(m), on = _model is { WritesOn: true };
        WhileLoading(() => WritesCheck.IsChecked = chosen);
        // Switching it off works without the headset; switching it on needs an answer from it first.
        WritesCheck.IsEnabled = chosen || _model is { Answered: true };
        WritesText.Text = $"Lets you change settings on the {m.Name} from the Headset page. These commands come from community notes and nobody has confirmed them on this model, " +
            "so a setting could end up wrong or the headset might need to be unplugged and plugged back in. " +
            (m.Family.Queries.Length > 0 && (m.Family.CanReportSettings) ? "BaseDeck backs up its current settings first, only sends values in the documented range, checks each change, "
                : "This model can't report its settings, so BaseDeck can't back them up or check a change: note your settings first. It only sends values in the documented range ") +
            "and goes back to read-only if the headset answers unexpectedly. Firmware is never touched.";
        WritesRestoreBtn.Visibility = _model?.Backup is { Empty: false, Written.Count: > 0 } && on ? Visibility.Visible : Visibility.Collapsed;
        WritesRestoreBtn.IsEnabled = !_restoringModel && _model?.Reading.Link == HeadsetLink.On;
        PageModel.ShowWrites(m, on, _model, _presets);
        if (_model is { } h) AllowWritesSoon(h);
    }

    // ---- Changing something -----------------------------------------------------------------------

    internal void ChangeOnModel(WriteControl control, int value)
    {
        _writesWanted[control.Opcode] = (control, value);
        WriteToModelSoon();
    }

    private void PutOnModel(EqPreset preset)
    {
        _writesEq = preset;
        WriteToModelSoon();
    }

    private void WriteToModelSoon() => (_modelWriter ??= new LatestWriter(_ => WriteToModelAsync())).Post(0);

    /// <summary>One at a time, and of each setting only what was chosen last.</summary>
    private async Task WriteToModelAsync()
    {
        while (!_exiting && _model is { WritesOn: true } h && (_writesWanted.Count > 0 || _writesEq != null))
        {
            string outcome;
            PageModel.SayWrite("Sending…");
            try { outcome = await WriteNextAsync(h); }
            catch (Exception e)
            {
                App.Log(e);
                outcome = $"Nothing was sent because something went wrong: {e.Message}";
            }
            if (_exiting || _model != h) return;
            PageModel.SayWrite(outcome);
            ShowModel();
        }
        _writesWanted.Clear();
        _writesEq = null;
    }

    private async Task<string> WriteNextAsync(ReadOnlyHeadset h)
    {
        if (_writesWanted.Count > 0)
        {
            var (opcode, (control, value)) = _writesWanted.First();
            _writesWanted.Remove(opcode);
            return Outcome($"{control.Label}: {control.Text(value)}", await h.ChangeAsync(control, value));
        }
        var preset = _writesEq!;
        _writesEq = null;
        // A preset file can ask for more than any headset has, as on the Nova Pro Wireless.
        var gains = await Task.Run(() => preset.HardwareGains.Select(Eq.HardwareEq.Quantize).ToArray());
        var result = await h.WriteEqAsync(preset.Name, Eq.HardwareEq.AsBands(gains));
        bool heard = result != WriteResult.Confirmed || h.Reading is not { CustomSlot: not null, EqName: not "Custom" };
        return Outcome($"EQ: {preset.Name}{(heard ? "" : " (saved as Custom; choose Custom on the base station to hear it)")}", result);
    }

    private static string Outcome(string what, WriteResult result) => result switch
    {
        WriteResult.Confirmed => $"{what}. Confirmed by the headset.",
        WriteResult.Sent => $"{what}. Sent, but this headset can't confirm it. Please check it yourself.",
        WriteResult.HeadsetOff => "Nothing was sent because the headset is off. Turn it on first.",
        WriteResult.NoBackup => "Nothing was sent because the original settings couldn't be backed up. Check that your disk isn't full.",
        WriteResult.NotUnderstood => "Nothing was sent because the headset doesn't tell this setting in a way BaseDeck understands, so it couldn't be backed up or checked.",
        WriteResult.Stopped => "The headset didn't respond as expected, so BaseDeck is back to read-only.",
        _ => "Nothing was sent because the headset was disconnected.",
    };

    private async void SaveOnModel()
    {
        if (_model is not { WritesOn: true } h) return;
        PageModel.SayWrite("Saving…");
        WriteResult result;
        try { result = await h.SaveAsync(); }
        catch (Exception e) { App.Log(e); if (!_exiting && _model == h) PageModel.SayWrite($"Couldn't save: {e.Message}"); return; }
        if (_exiting || _model != h) return;
        PageModel.SayWrite(result == WriteResult.Sent ? "Saved. The headset should keep these settings after it's turned off." : Outcome("", result));
        ShowModel();
    }

    private async void OnWritesRestore(object sender, RoutedEventArgs e)
    {
        if (_model is not { WritesOn: true, Backup: { } b }) return;
        if (Prompt.Confirm(this, "Restore original settings", $"Restore the settings of this headset that were backed up on {b.Taken:MMMM d, yyyy}?", "Restore")) await RestoreModelAsync();
    }

    internal async Task RestoreModelAsync()
    {
        if (_restoringModel || _model is not { WritesOn: true } h) return;
        _restoringModel = true;
        _writesWanted.Clear();
        _writesEq = null;
        SayWrites("Restoring…");
        ShowWrites();
        try
        {
            var result = await h.RestoreAsync();
            if (_exiting || _model != h || result == WriteResult.Stopped) return; // that has its own message
            SayWrites(result is WriteResult.Confirmed or WriteResult.Sent ? "Original settings restored." : Outcome("", result));
        }
        catch (Exception e)
        {
            // The file may have been edited, or hold something this headset can't take.
            App.Log(e);
            if (!_exiting && _model == h) SayWrites($"Couldn't restore all settings because the backup can't be used: {e.Message}");
        }
        finally { _restoringModel = false; if (!_exiting) ShowModel(); }
    }
}

using System.Windows;
using System.Windows.Threading;
using BaseDeck.Device;
using BaseDeck.Device.Models;

namespace BaseDeck.UI;

// Headsets other than the Nova Pro Wireless: they are shown, and changed only when their owner has allowed it (MainWindow.Writes.cs).
// While one is connected _dev is null, so nothing in the rest of the window can write to it, and the volume bridge has nothing to drive.
public partial class MainWindow
{
    private ReadOnlyHeadset? _model;      // the connected one
    private HeadsetModel? _shownModel;    // its kind; stays while it is unplugged, so its owner doesn't get another headset's page
    private HeadsetFinder? _finder;
    private PluggedIn _pluggedIn = PluggedIn.Nothing;
    private int _portTick, _modelChanged;
    private bool _lookingAround, _askingAgain;
    private bool _cantOpen;               // it is there, but in use or not as expected
    private const string Starting = "Starting…";

    private void StartModels()
    {
        if (_services.Headsets == null) return;
        _finder = new HeadsetFinder(_services.Headsets);
        PageModel.ReportRequested += CopyReport;
        PageModel.AgainRequested += AskAgain;
        PageModel.ChangeRequested += ChangeOnModel;
        PageModel.EqRequested += PutOnModel;
        PageModel.SaveRequested += SaveOnModel;
        if (_settings.LastModel is string id && ushort.TryParse(id, System.Globalization.NumberStyles.HexNumber, null, out var pid) && HeadsetModels.Find(pid) is { } last)
        {
            ShowConnection("Bad", "Not plugged in"); // as far as is known yet
            ShowModelPage(last);
        }
    }

    /// <summary>There is no base station of a Nova Pro Wireless. True when there is something else to show or say.</summary>
    private async Task<bool> ConnectModelAsync()
    {
        if (_finder is not { } finder) return false;
        _pluggedIn = await Task.Run(finder.Look);
        if (_exiting || _paused) return true;
        if (_pluggedIn.Station) return false; // it was plugged in this moment: the next try opens it
        if (_pluggedIn.Models.Count == 0)
        {
            var advice = _pluggedIn.LeftAlone.Select(HeadsetIds.Advice).FirstOrDefault(a => a != null);
            if (advice == null && _shownModel == null) return false;
            _wasAbsent = true;
            _cantOpen = false;
            _absentSince ??= _everConnected ? Clock : DateTime.MinValue;
            // Those two say which headset it is, although it can't be read there.
            if (_pluggedIn.LeftAlone.Contains(HandsOff.WrongPortElite)) ShowModelPage(HeadsetModels.Find(0x2270));
            else if (_pluggedIn.LeftAlone.Contains(HandsOff.WrongPortOmni)) ShowModelPage(HeadsetModels.Find(0x2290));
            if (advice is { } a) ShowDisconnected(a.Status, a.Advice);
            else ShowDisconnected("Not plugged in", Clock - _absentSince > TimeSpan.FromSeconds(10)
                ? $"Plug the {(_shownModel!.Family.Wireless ? $"{_shownModel.Family.Plug} for the " : "")}{_shownModel.Name} into this PC and BaseDeck will connect automatically." : null, NoticeKind.Info);
            return true;
        }

        var model = _pluggedIn.Models[0];
        ReadOnlyHeadset? h;
        bool toWrite = WritesChosen(model);
        try { h = await Task.Run(() => finder.Open(model, toWrite)); }
        catch (StationUnavailableException e) when (toWrite && model.Family.Queries.Length == 0)
        {
            // It is only opened to write to it. Without that, there is still what it always shows.
            if (_exiting || _paused) return true;
            ShowModelPage(model);
            BackToReadOnly(model, $"it can't be opened ({e.Message.TrimEnd('.')})");
            h = await Task.Run(() => finder.Open(model));
        }
        catch (StationUnavailableException e)
        {
            if (_exiting || _paused) return true;
            _wasAbsent = _cantOpen = true;
            ShowModelPage(model);
            ShowDisconnected("Can't be read", e.Message);
            return true;
        }
        if (_exiting || _paused) { h?.Dispose(); return true; }
        if (h == null) { if (_shownModel == null) return false; ShowDisconnected("Not plugged in"); return true; } // gone since

        _model = h;
        _cantOpen = false;
        ShowModelPage(model);
        if (_settings.LastModel != $"{model.Id:X4}") { _settings.LastModel = $"{model.Id:X4}"; _settings.Save(); }
        h.Changed += () =>
        {
            // A dial being turned sends dozens of these: show the last one, not all.
            if (Interlocked.Exchange(ref _modelChanged, 1) == 0) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _modelChanged = 0; if (_model == h) ShowModel(); });
        };
        h.WritesStopped += why => Dispatcher.BeginInvoke(() => OnWritesStopped(h, why));
        h.Disconnected += () => Dispatcher.BeginInvoke(() => OnModelGone(h));
        _volumePoll.Stop(); // there is no volume to follow
        Notices.Remove("connection");
        Notices.Remove("gg"); // nothing here to disagree with it about
        bool starting = _wasAbsent && model.Family.Queries.Length > 0;
        (_wasAbsent, _absentSince, _everConnected) = (false, null, true);
        if (starting) ShowConnection("Warn", Starting);
        ShowModel();
        if (h.Gone) { OnModelGone(h); return true; } // before anyone was listening for that
        // GG itself leaves these alone for some seconds after they get power.
        _ = AskModelAsync(h, starting ? 1.25 : 0, first: true);
        return true;
    }

    /// <summary>Read it all; at the start try a few times, but not for ever: some headsets don't take questions well.</summary>
    /// <returns>Whether it answered this time.</returns>
    private async Task<bool> AskModelAsync(ReadOnlyHeadset h, double wait, bool first = false)
    {
        bool ok = false;
        try
        {
            for (int attempt = 0; attempt < (first ? 3 : 1); attempt++)
            {
                double pause = attempt == 0 ? wait : attempt;
                if (pause > 0) await Task.Delay(_services.StartTime * pause);
                if (_exiting || _model != h) return false;
                ok = await (first && attempt == 0 ? h.StartAsync() : h.ReadAsync(all: true));
                if (_exiting || _model != h) return false;
                if (h.Answered) break;
            }
            _modelAsked = true;
            ShowModel();
            if (h.Answered) return ok;
            Notices.Show("connection", NoticeKind.Warning, h.Odd != null
                ? $"This {h.Model.Name} responds differently than BaseDeck expects, so its values aren't shown. Please copy a test report and open an issue on GitHub to help us fix this."
                : $"The {h.Model.Family.Plug} is plugged in, but it isn't responding. Unplug it, wait a few seconds, and plug it back in.");
        }
        catch (Exception e) { LogUnlessGone(e); }
        return ok;
    }
    private bool _modelAsked; // and it has had its chance to answer

    private async void AskAgain()
    {
        if (_askingAgain || _model is not { } h) return;
        _askingAgain = true;
        PageModel.Say("Refreshing…");
        bool ok = await AskModelAsync(h, 0);
        _askingAgain = false;
        if (!_exiting && _model == h) PageModel.Say(ok ? "Refreshed." : "No response from headset.");
    }

    /// <summary>One-shot probe after S0ix resume so stale HID handles recover immediately.</summary>
    internal async Task<bool> ProbeModelOnResumeAsync(ReadOnlyHeadset h)
    {
        if (_exiting || _paused || _model != h) return false;
        try
        {
            bool ok = await h.ProbeOnResumeAsync();
            if (!_exiting && !_paused && _model == h) ShowModel();
            return ok;
        }
        catch (Exception e) { LogUnlessGone(e); return false; }
    }

    private void LeaveModel()
    {
        if (_model is not { } h) return;
        _model = null;
        _writesTried = null;
        _writesWanted.Clear(); // chosen for this connection: nothing of it may go out when the headset comes back
        _writesEq = null;
        _modelAsked = false;
        h.Dispose();
        if (!_exiting) _volumePoll.Start();
    }

    private void OnModelGone(ReadOnlyHeadset h)
    {
        if (_exiting || _paused || _model != h) return;
        LeaveModel();
        _wasAbsent = true;
        ShowDisconnected("Not plugged in");
    }

    /// <summary>
    /// While a headset is connected: has the Nova Pro Wireless been plugged in, or another one that comes first? Only looks at the
    /// names of what is plugged in. A headset that is never spoken to can be missed no other way, so for that one it looks more often.
    /// </summary>
    private async Task WatchPortsAsync(bool force = false)
    {
        if (_exiting || _paused || _connecting || _lookingAround || _model is not { } h || _finder == null) return;
        if (!force && h.Model.Family.Queries.Length > 0 && ++_portTick % 5 != 0) return;
        _lookingAround = true;
        try
        {
            var now = await Task.Run(_finder.Look);
            if (_exiting || _model != h) return;
            if (!now.Station && now.Models.Count > 0 && now.Models[0].Id == h.Model.Id)
            {
                bool same = now.Models.SequenceEqual(_pluggedIn.Models);
                _pluggedIn = now;
                if (!same) ShowModel();
                return;
            }
            OnModelGone(h);
        }
        catch (Exception e) { App.Log(e); return; }
        finally { _lookingAround = false; }
        await ConnectAsync();
    }

    /// <summary>The Headset tab shows this model's page, or with null the Nova Pro Wireless and all its controls.</summary>
    private void ShowModelPage(HeadsetModel? model)
    {
        if (model == _shownModel) return;
        _shownModel = model;
        _micLevel.Model = model?.Id;
        if (model == null && _settings.LastModel != null) { _settings.LastModel = null; _settings.Save(); }
        bool open = TabHeadset.IsChecked == true && _welcome == null; // the welcome shows the right page when it ends
        PageModel.Visibility = open && model != null ? Visibility.Visible : Visibility.Collapsed;
        PageHeadset.Visibility = open && model == null ? Visibility.Visible : Visibility.Collapsed;
        // Neither works with a headset that nothing is written to.
        BridgeCard.Visibility = BackupCard.Visibility = BaseStation.Visibility = model == null ? Visibility.Visible : Visibility.Collapsed;
        BatteryPill.Visibility = model is { Family.Wireless: false } ? Visibility.Collapsed : Visibility.Visible;
        BatteryAlertCheck.Visibility = TrayBatteryCheck.Visibility = model is { Family.TellsBattery: false } ? Visibility.Collapsed : Visibility.Visible;
        ShowModel();
        ShowMixDial();
        PageMic.ShowReadOnlyModel(model != null);
        Notices.Remove("writes");
        SayWrites("");
        Spatial.Use(model?.Id);
        ShowGame();
        LookForMixOutputSoon();
        ShowTrayText();
    }

    private void ShowModel()
    {
        ShowWelcomeState();
        ShowWrites();
        if (_shownModel is not { } m) return;
        var h = _model;
        var r = h?.Reading;
        if (h != null && r != null)
        {
            bool on = r.Link == HeadsetLink.On;
            if (h.Answered) Notices.Remove("connection");
            _headsetOn = on;
            _hs = new HeadsetStatus
            {
                Station = true, HeadsetOn = r.Link == null ? null : on, Battery = r.Battery, Charging = r.Power == null ? null : r.Power == HeadsetPower.Charging,
                SpareKnown = r.Spare != null, Spare = r.Spare, MicMuted = r.MicMuted,
            };
            if (h.Answered || _modelAsked) ShowConnection(on ? "Good" : "Warn", h.LinkText(r));
            else if (ConnText.Text != Starting) ShowConnection("Warn", "Reading…");
            ConnText.ToolTip = $"Model {m.Id:X4}, firmware {r.Firmware ?? "unknown"}";
            BatteryPanel.Children.Clear();
            BatteryPanel.Children.Add(BatteryBadge.Create("Headset", r.Battery, r.Power == HeadsetPower.Charging,
                on ? r.Battery == null ? "battery unknown" : m.BatteryText(r, withPower: false) : r.Link == null ? "—" : "off"));
            if (r.Spare is int spare)
            {
                BatteryPanel.Children.Add(new FrameworkElement { Width = 14 });
                BatteryPanel.Children.Add(BatteryBadge.Create("Base station", spare, true, null));
            }
            if (r.Battery is int left) CheckLowBattery(left, r.Spare, on, r.Power is HeadsetPower.Charging or HeadsetPower.PluggedIn, m.BatteryText(r, withPower: false), swappable: r.Spare != null);
            PublishHeadset();
        }
        else ConnText.ToolTip = null;
        PageModel.Show(new(m, r, ConnText.Text, _connDot, _pluggedIn.Models.Where(o => h != null && o.Id != m.Id).ToList(), _ggRunning == true && h != null,
            h is { Model.Family.Queries.Length: > 0 } && _modelAsked && (m.Family.Poll == null || m.Family.ReadsOnce || !h.Answered), h != null || _cantOpen));
        ShowWelcomeState();
    }

    private async void CopyReport()
    {
        if (_shownModel is not { } shown || _finder is not { } finder) return;
        try
        {
            var parts = await Task.Run(() => finder.Parts(shown));
            if (_exiting || _shownModel != shown) return;
            // One that can't be opened can still tell what it looks like, which may be the reason.
            using var closed = _model == null ? new ReadOnlyHeadset(shown, null, null) : null;
            var text = (_model ?? closed!).Report(Install.SetupCommands.Version, _ggRunning, _pluggedIn.Models.Where(m => m.Id != shown.Id).Select(m => $"{m.Name} ({m.Id:X4})"), parts);
            PageModel.Say(_services.Copy(text) ? "Copied. Paste it into the GitHub issue with Ctrl+V." : "The clipboard is busy. Try again in a moment.");
        }
        catch (Exception e) { App.Log(e); PageModel.Say("Couldn't generate the test report. Try again in a moment."); }
    }

    /// <summary>The Nova Pro Wireless comes first; say so when that leaves out another headset, until the user has read it.</summary>
    private async Task NoteOtherHeadsetsAsync(NovaProDevice dev)
    {
        if (_finder is not { } finder) return;
        try
        {
            _pluggedIn = await Task.Run(finder.Look);
            if (_exiting || _dev != dev) return;
            var others = _pluggedIn.Models.Where(m => !_settings.ModelNoticeSeen.Contains($"also {m.Id:X4}")).ToList();
            if (others.Count == 0) { Notices.Remove("others"); return; }
            Notices.Show("others", NoticeKind.Info, $"Also plugged in: {string.Join(", ", others.Select(m => m.Name).Distinct())}. BaseDeck connects to one headset at a time and picked the Arctis Nova Pro Wireless. " +
                "Unplug its base station to view the other headset.", ("Got it", () =>
                {
                    _settings.ModelNoticeSeen.AddRange(others.Select(m => $"also {m.Id:X4}"));
                    _settings.Save();
                    Notices.Remove("others");
                }));
        }
        catch (Exception e) { App.Log(e); }
    }

    /// <summary>What fits in the pop-up at the tray.</summary>
    private static readonly string[] FlyoutRows = ["Volume", "Microphone", "Game/chat dial", "Noise control", "Microphone volume", "Sidetone", "EQ"];

    internal FlyoutState ModelFlyout(HeadsetModel m)
    {
        var r = _model?.Reading;
        bool on = r?.Link == HeadsetLink.On;
        return new FlyoutState
        {
            Title = m.Name, Status = ConnText.Text, Station = r != null, HeadsetOn = on, Battery = r?.Battery, Charging = r?.Power == HeadsetPower.Charging, Spare = r?.Spare,
            BatteryText = !m.Family.Wireless ? "" : r != null && on ? m.BatteryText(r, withPower: false) : null,
            Facts = r == null ? [] : m.Rows(r).Where(row => FlyoutRows.Contains(row.Label)).ToList(),
        };
    }

    private string ModelTrayText(HeadsetModel m)
    {
        if (_model?.Reading is not { } r) return $"{m.Name}\n{ConnText.Text}";
        string text = $"{m.Name}\n" + (r.Link == HeadsetLink.On && m.Family.Wireless ? $"Battery {m.BatteryText(r)}" : ConnText.Text);
        if (r.Spare is int spare) text += $" · spare {spare}%";
        return text + (r.MicMuted == true ? "\nMic muted" : "");
    }
}

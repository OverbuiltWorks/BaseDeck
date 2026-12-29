using System.Collections.Concurrent;
using System.Text;
using BaseDeck.Hid;

namespace BaseDeck.Device.Models;

/// <summary>
/// A headset that is only listened to and asked. Sends nothing but the questions in its family's list, checked right before the
/// write; every command that would change something is refused while the family isn't marked as tested in the code.
/// Whatever arrives is decoded, asked for or not: a late or doubled reply, or one to a question of SteelSeries GG, is as true as any.
/// </summary>
internal sealed class ReadOnlyHeadset : IDisposable
{
    internal const int PaceMs = 50, ReplyMs = 600;
    /// <summary>This many rounds in a row without an answer to the first question: the connection is dead even if Windows hasn't noticed.</summary>
    private const int MaxSilence = 3;
    /// <summary>Events that ask for a reading are answered together, and not more often than this.</summary>
    private static readonly TimeSpan EventGap = TimeSpan.FromSeconds(3);

    private readonly IHidChannel? _cmd, _events;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly ConcurrentDictionary<Query, TaskCompletionSource<bool>> _pending = new();
    private readonly object _lock = new();
    private readonly Dictionary<Query, (byte[] Raw, string? Odd)> _replies = new();
    private readonly List<string> _heard = new(); // events, for the test report
    private HeadsetReading _reading = new();
    private long _lastSend = -PaceMs, _lastStatus = -1, _lastPlanned = long.MinValue / 2;
    private int _disconnected, _silence, _planned;
    private volatile bool _planAll, _wanted, _started;

    public HeadsetModel Model { get; }
    /// <summary>What is known now. Never changed afterwards: a new one takes its place.</summary>
    public HeadsetReading Reading { get { lock (_lock) return _reading; } }
    /// <summary>The first question has been answered sensibly at least once.</summary>
    public bool Answered => Model.Family.Queries.Length == 0 || _lastStatus >= 0;
    /// <summary>Why the last status reply wasn't believed, or null.</summary>
    public string? Odd { get { lock (_lock) return Model.Family.Queries.Length > 0 && _replies.TryGetValue(Model.Family.Queries[0], out var r) ? r.Odd : null; } }

    /// <summary>The connection has ended. Look after subscribing to <see cref="Disconnected"/>: it may have happened before that.</summary>
    public bool Gone => Volatile.Read(ref _disconnected) != 0;

    /// <summary>Something to show has changed. Comes from any thread.</summary>
    public event Action? Changed;
    public event Action? Disconnected;

    public ReadOnlyHeadset(HeadsetModel model, IHidChannel? cmd, IHidChannel? events)
    {
        Model = model;
        _cmd = cmd;
        _events = events;
        if (model.Family.Queries.Length == 0) _reading.Link = HeadsetLink.On; // being plugged in is all there is to know
        if (cmd != null) _ = Task.Run(() => ListenAsync(cmd, events: false));
        if (events != null) _ = Task.Run(() => ListenAsync(events, events: true));
    }

    // ---- Listening -----------------------------------------------------------------------------

    private async Task ListenAsync(IHidChannel from, bool events)
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var r = await from.ReadAsync(_cts.Token).ConfigureAwait(false);
                if (r.Length == 0) { SignalDisconnect(); break; }
                if (r.Length < 5) continue;
                // The Elite and Omni have both kinds on one interface, told apart by the report id.
                if (!events && r[0] == Model.Family.Report) Reply(r.AsSpan(1).ToArray());
                else if (events && r[0] == Model.Family.EventReport) Event(r.AsSpan(1).ToArray());
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception e)
        {
            // Windows can also abort a read by itself, for example when the port is reset: as in NovaProDevice.
            if (e is not (System.IO.IOException or ObjectDisposedException or OperationCanceledException)) App.Log(e);
            SignalDisconnect();
        }
    }

    private void Reply(byte[] d)
    {
        var q = Model.Family.Queries.FirstOrDefault(q => !q.Feature && q.Answers(d));
        if (q == null) return;
        bool good = Take(q, d, out bool cameOn);
        if (_pending.TryRemove(q, out var waiting)) waiting.TrySetResult(good);
        else if (cameOn) Plan(all: true); // someone else's question told us
    }

    /// <summary>Decode a reply. One with a value out of range is not believed at all: what was known stays.</summary>
    private bool Take(Query q, byte[] d, out bool cameOn)
    {
        string? odd;
        lock (_lock)
        {
            var next = _reading with { };
            try { odd = d.Length < q.MinLength ? $"only {d.Length} bytes" : q.Decode(Model, d, next); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) { odd = "values out of range"; }
            cameOn = odd == null && _reading.Link != HeadsetLink.On && next.Link == HeadsetLink.On;
            if (odd == null) _reading = next;
            if (odd != null && (!_replies.TryGetValue(q, out var before) || before.Odd != odd))
                App.Log($"{Model.Name} ({Model.Id:X4}): unexpected {q.What} reply ({odd}): {Hex(q.NameFrom > 0 ? WithoutName(q, d) : Documented(q, d))}");
            _replies[q] = (d, odd);
        }
        if (odd != null) return false;
        if (q == Model.Family.Queries[0]) _lastStatus = Environment.TickCount64;
        NotifyChanged();
        return true;
    }

    private void Event(byte[] d)
    {
        if (Model.Family.Event == null) return;
        After after;
        lock (_lock)
        {
            var next = _reading with { };
            after = Model.Family.Event(Model, d, next);
            if (after == After.Show) _reading = next;
            var text = Hex(d.AsSpan(0, Math.Min(5, d.Length)));
            if (!_heard.Contains(text)) { _heard.Add(text); if (_heard.Count > 16) _heard.RemoveAt(0); }
        }
        if (after == After.Show) NotifyChanged();
        else if (after != After.Nothing) Plan(after == After.AskAll);
    }

    private void NotifyChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>One reading after a burst of events.</summary>
    private async void Plan(bool all)
    {
        if (all) _planAll = true;
        _wanted = true; // during the first reading it waits for the end of that
        if (!_started || Interlocked.Exchange(ref _planned, 1) != 0) return;
        try
        {
            long wait = Math.Max(300, _lastPlanned + (long)EventGap.TotalMilliseconds - Environment.TickCount64);
            await Task.Delay((int)wait, _cts.Token).ConfigureAwait(false);
            _lastPlanned = Environment.TickCount64;
            bool everything = _planAll;
            _planAll = _wanted = false;
            Interlocked.Exchange(ref _planned, 0);
            await ReadAsync(everything).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { App.Log(e); }
    }

    // ---- Asking --------------------------------------------------------------------------------

    /// <summary>
    /// First reading; after that events and, where the family allows it, a question now and then keep it up to date.
    /// </summary>
    public async Task<bool> StartAsync()
    {
        bool ok = await ReadAsync(all: true).ConfigureAwait(false);
        _started = true;
        if (_wanted) Plan(all: false);
        if (Model.Family.Poll is { } every && _cmd != null) _ = Task.Run(() => PollAsync(every));
        return ok;
    }

    private async Task PollAsync(TimeSpan every)
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                // GG asks the same question all the time: its answers arrive here too, and then there is no need to ask as well.
                long since = Environment.TickCount64 - Math.Max(0, _lastStatus);
                bool fresh = _lastStatus >= 0 && since < every.TotalMilliseconds;
                await Task.Delay(fresh ? TimeSpan.FromMilliseconds(every.TotalMilliseconds - since + 5) : every, _cts.Token).ConfigureAwait(false);
                if (_lastStatus >= 0 && Environment.TickCount64 - _lastStatus < every.TotalMilliseconds) continue;
                await ReadAsync(all: false).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { App.Log(e); }
    }

    /// <summary>One-shot probe on system resume (especially for Poll == null headsets like Nova 5): disconnects immediately if the HID handle is stale.</summary>
    public async Task<bool> ProbeOnResumeAsync()
    {
        try { return await ReadAsync(all: true, disconnectOnSilence: true).ConfigureAwait(false); }
        catch (System.IO.IOException)
        {
            if (!_cts.IsCancellationRequested) SignalDisconnect();
            return false;
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return false; }
    }

    /// <summary>Ask for the status, and for everything else when told to or when the headset has just come on. True when the status was answered.</summary>
    public async Task<bool> ReadAsync(bool all, bool disconnectOnSilence = false)
    {
        if (_cmd == null || Model.Family.Queries.Length == 0) return Answered;
        await _io.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            bool wasOn = Reading.Link == HeadsetLink.On;
            bool ok = await AskAsync(Model.Family.Queries[0]).ConfigureAwait(false);
            if (ok) _silence = 0;
            else if ((disconnectOnSilence || ++_silence >= MaxSilence) && _lastStatus >= 0) { SignalDisconnect(); return false; }
            if (!ok) return false;
            bool on = Reading.Link == HeadsetLink.On;
            foreach (var q in Model.Family.Queries.Skip(1))
            {
                if (!all && !(on && !wasOn)) break;
                if (q.HeadsetOn && !on) continue;
                bool known; lock (_lock) known = _replies.TryGetValue(q, out var r) && r.Odd == null;
                if (q.Once && known) continue;
                await AskAsync(q).ConfigureAwait(false);
            }
            return true;
        }
        catch (System.IO.IOException) when (!_cts.IsCancellationRequested) { SignalDisconnect(); return false; }
        finally { try { _io.Release(); } catch (ObjectDisposedException) { } }
    }

    /// <summary>Ask one question; once more if the reply is garbled or missing. True when it was answered sensibly.</summary>
    private async Task<bool> AskAsync(Query q)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[q] = reply;
            try
            {
                try { await SendAsync(q.Payload).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { continue; } // a hung USB port
                if (q.Feature)
                {
                    await Task.Delay(PaceMs, _cts.Token).ConfigureAwait(false);
                    var f = await _cmd!.GetFeatureAsync(Model.Family.Report, _cts.Token).ConfigureAwait(false);
                    // The reply may start with the question or with the report id. In that order: the first EQ band can look like the question too.
                    if (f != null && (q.Answers(f) ? f : f.Length > 1 && q.Answers(f.AsSpan(1)) ? f[1..] : null) is { } d && Take(q, d, out _)) return true;
                }
                else if (await reply.Task.WaitAsync(TimeSpan.FromMilliseconds(ReplyMs), _cts.Token).ConfigureAwait(false)) return true;
            }
            catch (TimeoutException) { }
            finally { _pending.TryRemove(q, out _); }
        }
        return false;
    }

    /// <summary>
    /// The only place that writes. A question from the family's list, or, once an owner has tested the family, one of its commands
    /// with values in range. Everything else throws.
    /// </summary>
    internal async Task SendAsync(byte[] payload)
    {
        var f = Model.Family;
        bool allowed = !HeadsetIds.LeftAlone.ContainsKey(Model.Id) && (f.MayAsk(payload) || (f.OwnerHasTested && f.IsWrite(payload)));
        if (!allowed || _cmd == null) throw new InvalidOperationException($"Refused to send {Convert.ToHexString(payload)} to {Model.Name} ({Model.Id:X4}).");
        long wait = PaceMs - (Environment.TickCount64 - _lastSend);
        if (wait > 0) await Task.Delay((int)Math.Min(wait, PaceMs), _cts.Token).ConfigureAwait(false);
        try { await _cmd.WriteAsync([f.Report, .. payload], _cts.Token).ConfigureAwait(false); }
        finally { _lastSend = Environment.TickCount64; }
    }

    private void SignalDisconnect()
    {
        if (Interlocked.Exchange(ref _disconnected, 1) == 0)
        {
            try { Disconnected?.Invoke(); }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disconnected, 1);
        _cts.Cancel();
        _cmd?.Dispose();
        _events?.Dispose();
    }

    // ---- Test report ---------------------------------------------------------------------------

    /// <summary>
    /// For an owner to paste into an issue: what the headset answered and what BaseDeck made of it. No serial number, no device path
    /// (Windows puts numbers of this PC into it), and no names the owner gave to an EQ.
    /// </summary>
    /// <param name="parts">How it presents itself to Windows, see <see cref="HeadsetFinder.Parts"/>.</param>
    public string Report(string appVersion, bool? ggRunning, IEnumerable<string> alsoPluggedIn, IEnumerable<string>? parts = null)
    {
        var f = Model.Family;
        var r = Reading;
        var sb = new StringBuilder();
        sb.AppendLine("BaseDeck test report");
        sb.AppendLine($"Headset: {Model.Name}, id 1038:{Model.Id:X4} ({f.Name})");
        sb.AppendLine($"Firmware: {r.Firmware ?? "not told"}{(_cmd?.Info.Revision is > 0 and int rev ? $", USB revision {rev >> 8:X}.{rev & 0xFF:X2}" : "")}");
        sb.AppendLine($"BaseDeck {appVersion}, Windows {Environment.OSVersion.Version}, SteelSeries GG {(ggRunning switch { true => "running", false => "not running", _ => "unknown" })}");
        foreach (var other in alsoPluggedIn) sb.AppendLine("Also plugged in: " + other);
        foreach (var (what, ch) in new[] { ("Questions", _cmd), ("Events", _events) })
            sb.AppendLine($"{what}: " + (ch == null ? "not opened" : $"{(what == "Events" ? f.EventInterface : f.Interface)}, page {ch.Info.UsagePage:X4}, report {(what == "Events" ? f.EventReport : f.Report):X2}, " +
                $"lengths {ch.Info.InputLength}/{ch.Info.OutputLength}/{ch.Info.FeatureLength}"));
        foreach (var part in parts ?? []) sb.AppendLine("Has: " + part);

        sb.AppendLine().AppendLine("What BaseDeck shows");
        foreach (var (label, text) in Summary(r)) sb.AppendLine($"  {label}: {text}");

        sb.AppendLine().AppendLine("What the headset answered (hex; the first byte repeats the question; only bytes with a known meaning, without zeros at the end)");
        if (f.Queries.Length == 0) sb.AppendLine("  Nothing was asked: this headset has nothing to tell that is known well enough.");
        lock (_lock)
        {
            foreach (var q in f.Queries)
            {
                sb.Append($"  {Hex(q.Payload)}  {q.What}: ");
                if (!_replies.TryGetValue(q, out var a)) { sb.AppendLine(_cmd == null ? "not asked" : q.HeadsetOn && r.Link != HeadsetLink.On ? "not asked, the headset is off" : "no answer"); continue; }
                sb.AppendLine(a.Odd == null ? "understood" : $"NOT understood ({a.Odd})");
                // Not only when it is known to be an own name: one that wasn't understood may be one too.
                bool name = q.NameFrom > 0 && !(a.Odd == null && !r.EqNameIsOwn);
                sb.AppendLine("    " + Hex(name ? WithoutName(q, a.Raw) : Documented(q, a.Raw)) + (name ? " (the name is left out)" : ""));
            }
            sb.AppendLine().AppendLine("What it reported by itself since then");
            if (_heard.Count == 0) sb.AppendLine("  Nothing yet. Turn the dial, mute the microphone or switch the headset off and on, and copy the report again.");
            foreach (var e in _heard) sb.AppendLine("  " + e);
        }
        sb.AppendLine().AppendLine("Please note: is anything above wrong? What does the headset or SteelSeries GG show instead (for example, battery level)? Does Windows volume control adjust its volume?");
        return sb.ToString();
    }

    /// <summary>Everything that is shown, as plain lines.</summary>
    public IEnumerable<(string Label, string Text)> Summary(HeadsetReading r)
    {
        yield return ("Connection", LinkText(r));
        if (Model.Family.Wireless && r.Link == HeadsetLink.On) yield return ("Battery", Model.BatteryText(r));
        if (r.Spare is int spare) yield return ("Spare battery", $"{spare}%");
        foreach (var row in Model.Rows(r)) yield return row.Label == "EQ" && r.EqNameIsOwn ? ("EQ", "one of the owner's own") : row;
    }

    /// <summary>One or two words for the top of the window.</summary>
    public string LinkText(HeadsetReading r) => r.Link switch
    {
        HeadsetLink.On => "Connected", HeadsetLink.Off => "Headset is off", HeadsetLink.NotPaired => "No headset paired", _ => Odd == null ? "Not answering" : "Answers unclear",
    };

    /// <summary>
    /// The part of a reply that has a meaning. What follows can be left over from an earlier reply, even from one to another
    /// program that asked for the serial number: that must not get into a report or the log.
    /// </summary>
    private static ReadOnlySpan<byte> Documented(Query q, byte[] d) => d.AsSpan(0, Math.Min(q.MinLength, d.Length));

    private static ReadOnlySpan<byte> WithoutName(Query q, byte[] d) => d.AsSpan(0, Math.Min(q.NameFrom, d.Length));

    private static string Hex(ReadOnlySpan<byte> d)
    {
        int end = Math.Max(d.LastIndexOfAnyExcept((byte)0) + 1, Math.Min(d.Length, 2));
        return string.Join(" ", d[..end].ToArray().Select(b => b.ToString("X2")));
    }
}

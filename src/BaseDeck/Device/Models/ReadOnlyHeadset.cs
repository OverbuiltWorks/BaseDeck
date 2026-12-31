using System.Collections.Concurrent;
using System.Text;
using BaseDeck.Eq;
using BaseDeck.Hid;

namespace BaseDeck.Device.Models;

/// <summary>How a change went.</summary>
internal enum WriteResult
{
    /// <summary>The headset tells the new value.</summary>
    Confirmed,
    /// <summary>It was sent, and the headset still answers as it should, but it can't tell this setting.</summary>
    Sent,
    /// <summary>Nothing was sent: the headset is off.</summary>
    HeadsetOff,
    /// <summary>Nothing was sent: the old value couldn't be saved first.</summary>
    NoBackup,
    /// <summary>Nothing was sent: this setting is one the headset tells, but its value makes no sense, so it could be neither put back nor checked.</summary>
    NotUnderstood,
    /// <summary>Something was wrong, and from now on nothing is written any more.</summary>
    Stopped,
    /// <summary>Unplugged, or writing isn't allowed.</summary>
    NotSent,
}

/// <summary>
/// A headset that is only listened to and asked. Sends nothing but the questions in its family's list, checked right before the
/// write; every command that would change something is refused while the family isn't marked as tested in the code and the owner
/// hasn't allowed it with <see cref="AllowWritesAsync"/>.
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
    /// <summary>The questions whose last answer was understood and is still true: a headset that goes off takes what is in it along.</summary>
    private readonly HashSet<Query> _clear = new();
    private readonly List<string> _heard = new(); // events, for the test report
    private HeadsetReading _reading = new();
    private long _lastSend = -PaceMs, _lastStatus = -1, _lastPlanned = long.MinValue / 2;
    private int _disconnected, _silence, _planned;
    private volatile bool _planAll, _wanted, _started, _writes;
    private ModelBackup? _backup;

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
            if (odd == null) { _reading = next; _clear.Add(q); ForgetWhatIsAway(); } else _clear.Remove(q);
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
            if (after == After.Show) { _reading = next; ForgetWhatIsAway(); }
            var text = Hex(d.AsSpan(0, Math.Min(5, d.Length)));
            if (!_heard.Contains(text)) { _heard.Add(text); if (_heard.Count > 16) _heard.RemoveAt(0); }
        }
        if (after == After.Show) NotifyChanged();
        else if (after != After.Nothing) Plan(after == After.AskAll);
    }

    /// <summary>Inside the lock.</summary>
    private void ForgetWhatIsAway() { if (_reading.Link != HeadsetLink.On) _clear.RemoveWhere(q => q.HeadsetOn); }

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
        bool nonsense = false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            nonsense = false;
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
                    if (f != null && (q.Answers(f) ? f : f.Length > 1 && q.Answers(f.AsSpan(1)) ? f[1..] : null) is { } d) { if (Take(q, d, out _)) return true; nonsense = true; }
                }
                else if (await reply.Task.WaitAsync(TimeSpan.FromMilliseconds(ReplyMs), _cts.Token).ConfigureAwait(false)) return true;
                else nonsense = true;
            }
            catch (TimeoutException) { }
            finally { _pending.TryRemove(q, out _); }
        }
        lock (_lock) _clear.Remove(q);
        // Twice in a form it shouldn't have: whatever has happened to this headset, it isn't the one its commands were written down for.
        if (!nonsense || !_writes) return false;
        string? odd; lock (_lock) odd = _replies.TryGetValue(q, out var a) ? a.Odd : null;
        Stop($"its {q.What} reply made no sense ({odd ?? "not understood"})");
        return false;
    }

    /// <summary>
    /// The only place that writes. A question from the family's list, or, once an owner has tested the family or allowed it for this
    /// headset, one of its commands with values in range. Everything else throws.
    /// </summary>
    internal async Task SendAsync(byte[] payload, bool feature = false)
    {
        if (!MaySend(payload)) throw new InvalidOperationException($"Refused to send {Convert.ToHexString(payload)} to {Model.Name} ({Model.Id:X4}).");
        long wait = PaceMs - (Environment.TickCount64 - _lastSend);
        if (wait > 0) await Task.Delay((int)Math.Min(wait, PaceMs), _cts.Token).ConfigureAwait(false);
        try
        {
            if (!feature) { await _cmd!.WriteAsync([Model.Family.Report, .. payload], _cts.Token).ConfigureAwait(false); return; }
            if (payload.Length + 1 > _cmd!.Info.FeatureLength) throw new System.IO.IOException("The headset has no room for this report.");
            var report = new byte[_cmd.Info.FeatureLength];
            report[0] = Model.Family.Report;
            payload.CopyTo(report, 1);
            await _cmd.SetFeatureAsync(report, _cts.Token).ConfigureAwait(false);
        }
        finally { _lastSend = Environment.TickCount64; }
    }

    private bool MaySend(ReadOnlySpan<byte> payload)
    {
        var f = Model.Family;
        return _cmd != null && !HeadsetIds.LeftAlone.ContainsKey(Model.Id)
            && (f.MayAsk(payload) || ((f.OwnerHasTested || _writes) && (f.IsWrite(payload) || f.IsEqWrite(payload))));
    }

    // ---- Writing, once the owner has allowed it --------------------------------------------------

    /// <summary>How long a headset gets to take over a change before it is asked, the second time longer; and after a save, when some hear nothing for 1.5 s.</summary>
    private const int SettleMs = 150, SecondLookMs = 500, SavedMs = 1700;

    /// <summary>Commands may go out.</summary>
    public bool WritesOn => _writes;
    /// <summary>The settings as they were before the first change. Null while writing was never allowed.</summary>
    public ModelBackup? Backup => _backup;
    /// <summary>Something was wrong with an answer, so this headset is only read again. With the reason, as the end of a sentence. Comes from any thread.</summary>
    public event Action<string>? WritesStopped;

    /// <summary>
    /// The owner wants to try this model's commands. Only if it has answered in the form BaseDeck knows, and only once its settings
    /// are in a file.
    /// </summary>
    /// <returns>Null, or why it stays read-only, as the end of a sentence.</returns>
    public async Task<string?> AllowWritesAsync()
    {
        if (_writes) return null;
        if (_cmd == null || HeadsetIds.LeftAlone.ContainsKey(Model.Id) || !Model.Family.AllCommands.Any()) return "there is no way to write to it";
        if (Model.Family.Queries.Length > 0 && !await ReadAsync(all: true).ConfigureAwait(false))
            return Odd is string odd ? $"it answers differently than BaseDeck expects ({odd})" : "it isn't answering";
        if (Unclear() is { } q) return WhyUnclear(q); // half of its settings aren't a backup, and what it doesn't tell can't be checked
        var backup = ModelBackup.Keep(Model, Reading, _backup);
        if (backup is not { Unwritten: null }) return $"its settings couldn't be backed up{(backup?.Unwritten is string why ? $": {why.TrimEnd('.')}" : "")}";
        _backup = backup;
        if (Gone) return "it was unplugged";
        _writes = true;
        return null;
    }

    /// <summary>The first question that could be asked now but has no answer that is understood, or null. The first of all is asked before each of the others.</summary>
    private Query? Unclear()
    {
        lock (_lock) return Model.Family.Queries.FirstOrDefault(q => (!q.HeadsetOn || _reading.Link == HeadsetLink.On) && !_clear.Contains(q));
    }

    private string WhyUnclear(Query q)
    {
        string? odd; lock (_lock) odd = _replies.TryGetValue(q, out var a) ? a.Odd : null;
        return odd != null ? $"its {q.What} reply made no sense ({odd})" : $"it didn't answer the question about its {q.What}";
    }

    /// <summary>The owner has changed their mind.</summary>
    public void ForbidWrites() => _writes = false;

    private WriteResult Stop(string why)
    {
        if (!_writes) return WriteResult.Stopped;
        _writes = false;
        App.Log($"{Model.Name} ({Model.Id:X4}): back to read-only because {why}.");
        try { WritesStopped?.Invoke(why); }
        catch (Exception ex) { App.Log(ex); }
        return WriteResult.Stopped;
    }

    /// <summary>Change one setting, and see that the headset took it over.</summary>
    public Task<WriteResult> ChangeAsync(WriteControl c, int value) =>
        WriteAsync(ModelBackup.Key(c.Opcode), [new(c.Encode(value))], c.Told && Model.Family.CanReportSettings, r => r.Values.ContainsKey(c.Opcode),
            r => !r.Values.TryGetValue(c.Opcode, out int now) ? $"it no longer tells \"{c.Label}\"" : now == value ? null : $"\"{c.Label}\" is still {c.Text(now)} instead of {c.Text(value)}");

    /// <summary>Put a curve on the headset.</summary>
    public Task<WriteResult> WriteEqAsync(string name, IReadOnlyList<ParametricBand> bands) =>
        WriteAsync(ModelBackup.EqKey, Model.Family.EqMessages(name, bands), Model.Family.CanReportSettings, r => r.OwnEq != null,
            r => r.OwnEq is not { } now ? "it no longer tells its EQ" : Same(now, bands) ? null : "the EQ it reports isn't the one that was sent");

    /// <summary>As close as the coarsest form can store it.</summary>
    private static bool Same(IReadOnlyList<ParametricBand> a, IReadOnlyList<ParametricBand> b) =>
        a.Count == b.Count && a.Zip(b).All(x => x.First.Enabled == x.Second.Enabled && (!x.First.Enabled
            || Math.Abs(x.First.Frequency - x.Second.Frequency) <= 1 && Math.Abs(x.First.Gain - x.Second.Gain) <= 0.26));

    /// <summary>Keep what was changed also without power. Flash wears, so this is only done when it is asked for.</summary>
    public Task<WriteResult> SaveAsync() => WriteAsync(null, [new([HeadsetFamily.SaveOpcode], SavedMs)], told: false, _ => false, _ => null);

    /// <summary>Put the settings back as they were, as far as they are known and differ. Ends at the first one that doesn't work.</summary>
    public async Task<WriteResult> RestoreAsync()
    {
        if (_backup is not { } b) return WriteResult.NotSent;
        var result = WriteResult.Confirmed;
        async Task<bool> Do(Task<WriteResult> change) => (result = await change.ConfigureAwait(false)) is WriteResult.Confirmed or WriteResult.Sent;
        foreach (var c in Model.Controls)
            if (b.Values.TryGetValue(ModelBackup.Key(c.Opcode), out int old) && c.Values.Contains(old) && !(Reading.Values.TryGetValue(c.Opcode, out int now) && now == old)
                && !await Do(ChangeAsync(c, old)).ConfigureAwait(false)) return result;
        if (b.Eq is { } eq && b.Written.Contains(ModelBackup.EqKey) && !(Reading.OwnEq is { } curve && Same(curve, eq))
            && !await Do(WriteEqAsync(b.EqName ?? "", eq)).ConfigureAwait(false)) return result;
        // Writing an EQ also chose the Custom preset.
        if (Model.Family.PresetControl is { } p && b.Values.TryGetValue(ModelBackup.Key(p.Opcode), out int preset) && p.Values.Contains(preset)
            && !(Reading.Values.TryGetValue(p.Opcode, out int plays) && plays == preset)) await Do(ChangeAsync(p, preset)).ConfigureAwait(false);
        return result;
    }

    /// <param name="key">What it is called in the backup; null when it changes no setting.</param>
    /// <param name="told">This model tells what is changed, so it must be known before, and checked afterwards.</param>
    /// <param name="tells">Does this reading, made from one reply alone, hold what was changed? So it is known which question to ask.</param>
    /// <param name="wrong">What is wrong with the headset's new state, or null.</param>
    private async Task<WriteResult> WriteAsync(string? key, IReadOnlyList<EqMessage> messages, bool told, Func<HeadsetReading, bool> tells, Func<HeadsetReading, string?> wrong)
    {
        if (!_writes) return WriteResult.NotSent;
        try
        {
            foreach (var m in messages) // all of them before the first goes out
                if (!MaySend(m.Payload)) throw new InvalidOperationException($"Refused to send {Convert.ToHexString(m.Payload)} to {Model.Name} ({Model.Id:X4}).");
            await _io.WaitAsync(_cts.Token).ConfigureAwait(false); // nothing in between
            try
            {
                if (!_writes || Gone) return WriteResult.NotSent;
                bool asks = Model.Family.Queries.Length > 0;
                if (asks && Reading.Link != HeadsetLink.On) return WriteResult.HeadsetOff;
                // It may have been off when writing was allowed, or have failed to answer since. Without an answer to everything there is
                // no whole backup, and nothing to check the change against.
                while (Unclear() is { } missing)
                    if (!await AskAsync(missing).ConfigureAwait(false)) return Gone ? WriteResult.NotSent : Stop(WhyUnclear(missing));
                if (asks && Reading.Link != HeadsetLink.On) return WriteResult.HeadsetOff; // one of the answers may have said so
                var q = told ? Telling(tells) : null;
                if (told && q == null) return WriteResult.NotUnderstood;
                // Null is a file that can't be read just now: it must neither be replaced nor done without.
                if (ModelBackup.Keep(Model, Reading, _backup) is not { } backup) return WriteResult.NoBackup;
                _backup = backup;
                if (key != null && !backup.BeforeWrite(key)) return WriteResult.NoBackup;
                try
                {
                    foreach (var m in messages)
                    {
                        await SendAsync(m.Payload, m.Feature).ConfigureAwait(false);
                        if (m.ThenWaitMs > 0) await Task.Delay(m.ThenWaitMs, _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is System.IO.IOException or TimeoutException or NotSupportedException || e is OperationCanceledException && !_cts.IsCancellationRequested)
                {
                    // Pulled out just now? Then that isn't the command's fault, and is noticed within a moment.
                    await Task.Delay(SettleMs, _cts.Token).ConfigureAwait(false);
                    if (Gone) return WriteResult.NotSent;
                    if (asks) await AskAsync(Model.Family.Queries[0]).ConfigureAwait(false); // throws when the connection is dead
                    return Stop($"it refused a command ({e.Message.TrimEnd('.')})");
                }
                if (!asks) { await Task.Delay(SettleMs, _cts.Token).ConfigureAwait(false); return Gone ? WriteResult.NotSent : WriteResult.Sent; }

                string? problem = null;
                foreach (int pause in new[] { SettleMs, SecondLookMs }) // a slow one gets a second chance
                {
                    await Task.Delay(pause, _cts.Token).ConfigureAwait(false);
                    if (!await AskAsync(q ?? Model.Family.Queries[0]).ConfigureAwait(false))
                    {
                        if (Gone) return WriteResult.NotSent;
                        if (!_writes) return WriteResult.Stopped; // an answer that made no sense
                        problem = "it stopped answering after a change";
                        continue;
                    }
                    var now = Reading;
                    if (now.Link != HeadsetLink.On) return WriteResult.Sent; // switched off, or linking again: nobody can say
                    if (!told) return WriteResult.Sent;
                    problem = wrong(now);
                    if (problem == null) return WriteResult.Confirmed;
                }
                return Stop(problem!);
            }
            finally { try { _io.Release(); } catch (ObjectDisposedException) { } }
        }
        catch (System.IO.IOException) when (!_cts.IsCancellationRequested) { SignalDisconnect(); return WriteResult.NotSent; }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return WriteResult.NotSent; }
        catch (InvalidOperationException) when (!_writes) { return WriteResult.NotSent; } // switched off this very moment
    }

    /// <summary>The question whose last answer held what somebody looks for, or null.</summary>
    private Query? Telling(Func<HeadsetReading, bool> tells)
    {
        lock (_lock)
            foreach (var q in Model.Family.Queries)
            {
                if (!_replies.TryGetValue(q, out var a) || a.Odd != null) continue;
                var alone = new HeadsetReading { Link = HeadsetLink.On };
                if (q.Decode(Model, a.Raw, alone) == null && tells(alone)) return q;
            }
        return null;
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
        if (_backup is { Written.Count: > 0 } b) sb.AppendLine($"Experimental writes: {(_writes ? "on" : "off again")}. Changed so far: {string.Join(", ", b.Written)}");
        else if (_writes) sb.AppendLine("Experimental writes: on, nothing changed yet");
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

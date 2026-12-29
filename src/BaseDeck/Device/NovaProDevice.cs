using System.Collections.Concurrent;
using BaseDeck.Eq;
using BaseDeck.Hid;

namespace BaseDeck.Device;

public enum NoiseMode : byte { Off = 0, Transparency = 1, Anc = 2 }

public sealed class DeviceState
{
    /// <summary>The base station answered at all.</summary>
    public bool Responding { get; set; }
    public bool HeadsetOnline { get; set; }
    public bool HeadsetCharging { get; set; }
    public int? HeadsetBattery { get; set; }   // percent
    public int? SpareBattery { get; set; }     // percent
    public NoiseMode? Noise { get; set; }
    public int? TransparencyLevel { get; set; } // 1..10
    public int? MicLed { get; set; }            // 1..10
    public int? AutoOff { get; set; }           // index 0..6
    public bool? MicMuted { get; set; }
    /// <summary>The headset has just linked and hasn't told its settings yet: those are left out, and worth reading again.</summary>
    public bool SettingsPending { get; set; }
    public int? StationVolume { get; set; }     // raw 0 (max) .. 56 (min)
    public int? Gain { get; set; }              // 1 low, 2 high
    public int? EqPreset { get; set; }          // 0..3 built-in, 4 custom, 5+ base-station game presets
    public double[]? CustomEq { get; set; }
    public int? MicVolume { get; set; }         // 1..10
    public int? Sidetone { get; set; }          // 0..3
    public bool? SonarModeOn { get; set; }
    public string? Firmware { get; set; }
    /// <summary>The base station's own settings, those that were read and make sense.</summary>
    public Dictionary<StationSetting, int> Station { get; } = new();
    public StreamMix? StreamMix { get; set; }
}

/// <summary>The base station is plugged in but can't be used right now; the message is for the user.</summary>
internal sealed class StationUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Arctis Nova Pro Wireless base station (GameDAC Gen 2), USB interface 4.
/// Windows splits that interface into two HID collections:
///   0xFFC0 — commands: output report [0x06, opcode, args…] (64 bytes); query replies come back as input report 0x06.
///   0xFF00 — events pushed by the base station as input report 0x07 (knob, battery, ANC, ChatMix…). Read only.
/// Nothing has to be said first. Commands are kept 50 ms apart, the rhythm other projects report from GG itself.
/// What may be sent is listed in <see cref="StationProtocol"/>.
/// </summary>
public sealed class NovaProDevice : IDisposable
{
    public const ushort VendorId = 0x1038;
    public static readonly ushort[] ProductIds = { 0x12E0, 0x12E5, 0x225D };
    /// <summary>What BaseDeck has actually been run on. Others share the protocol according to other projects.</summary>
    public const ushort TestedProductId = 0x12E0;
    public const string TestedFirmware = "0000.003.082";
    public const int VolumeSteps = 56; // raw station volume: 0 = max, 56 = min

    internal const int PaceMs = 50;
    /// <summary>After a query went unanswered, how long to wait for a second reply that supersedes the late one.</summary>
    private const int LateReplyMs = 150;
    /// <summary>This many queries in a row without an answer: the connection is dead even if Windows hasn't noticed.</summary>
    internal const int MaxSilence = 8;

    private readonly IHidChannel _cmd;
    private readonly IHidChannel? _events;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly ConcurrentDictionary<byte, TaskCompletionSource<byte[]>> _pending = new();
    private readonly ConcurrentDictionary<byte, bool> _overdue = new(); // queries that timed out and whose reply may still come
    private long _lastSendTick = -PaceMs;
    private int _disconnected;
    private int _silence;
    private bool _everAnswered;

    /// <summary>Raw input report pushed by the device (report id at [0]).</summary>
    public event Action<byte[]>? EventReceived;
    public event Action? Disconnected;
    public ushort ProductId => _cmd.Info.ProductId;

    /// <summary>
    /// Why nothing may be written: not read yet, or the replies don't look like this app expects.
    /// Null once <see cref="ReadStateAsync"/> has seen the layout it knows.
    /// </summary>
    public string? ReadOnlyReason { get; private set; } = NotYet;
    private const string NotYet = "the base station hasn't responded yet.";
    /// <summary>Only for want of an answer, so asking again can help.</summary>
    public bool Unread => ReadOnlyReason == NotYet;

    internal NovaProDevice(IHidChannel cmd, IHidChannel? events)
    {
        _cmd = cmd;
        _events = events;
        _ = Task.Run(() => ReadLoop(_cmd));
        if (_events != null) _ = Task.Run(() => ReadLoop(_events));
    }

    /// <summary>Find and open the base station, or null if it isn't plugged in.</summary>
    public static NovaProDevice? TryOpen()
    {
        var all = HidDevice.Enumerate(VendorId, ProductIds);
        var cmdInfo = all.FirstOrDefault(d => d.UsagePage == 0xFFC0 && d.OutputLength >= 64 && d.InputLength > 0 &&
                                              d.Path.Contains("mi_04", StringComparison.OrdinalIgnoreCase));
        if (cmdInfo == null) return null;
        // The events of the same base station: with two plugged in, don't mix them up.
        var evInfo = all.Where(d => d.UsagePage == 0xFF00 && d.InputLength > 0 && d.ProductId == cmdInfo.ProductId &&
                                    d.Path.Contains("mi_04", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(d => SameInterface(d.Path, cmdInfo.Path)).FirstOrDefault();
        HidDevice cmd;
        try { cmd = HidDevice.Open(cmdInfo); }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new StationUnavailableException(e.NativeErrorCode is 5 or 32
                ? "Another app has exclusive access to the base station."
                : $"Windows couldn't open the base station (error {e.NativeErrorCode}).", e);
        }
        HidDevice? ev = null;
        if (evInfo != null) { try { ev = HidDevice.Open(evInfo, readOnly: true); } catch (System.ComponentModel.Win32Exception e) { App.Log(e); } }
        return new NovaProDevice(cmd, ev);
    }

    /// <summary>
    /// Paths look like \\?\hid#vid_1038&amp;pid_12e0&amp;mi_04&amp;col01#a&amp;2ee5fa32&amp;0&amp;0000#{…}: collections of one
    /// interface differ in "colNN" and in the last number of the instance.
    /// </summary>
    internal static bool SameInterface(string a, string b)
    {
        static string? Instance(string path)
        {
            var parts = path.Split('#');
            if (parts.Length < 3 || !parts[1].Contains("mi_04", StringComparison.OrdinalIgnoreCase)) return null;
            int last = parts[2].LastIndexOf('&');
            return (last > 0 ? parts[2][..last] : parts[2]).ToLowerInvariant();
        }
        return Instance(a) is string x && x == Instance(b);
    }

    private void CancelPending()
    {
        foreach (var p in _pending.Values) p.TrySetCanceled();
    }

    private void SignalDisconnect()
    {
        if (Interlocked.Exchange(ref _disconnected, 1) == 0)
        {
            CancelPending();
            try { Disconnected?.Invoke(); }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    private async Task ReadLoop(IHidChannel dev)
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var r = await dev.ReadAsync(_cts.Token).ConfigureAwait(false);
                if (r.Length == 0) { SignalDisconnect(); break; }
                if (r.Length < 2) continue;
                if (r[0] == StationProtocol.Report)
                {
                    if (_pending.TryRemove(r[1], out var tcs)) tcs.TrySetResult(r);
                    else _overdue.TryRemove(r[1], out _); // the late reply came while nobody was asking: dealt with
                }
                else
                {
                    try { EventReceived?.Invoke(r); }
                    catch (Exception ex) { App.Log(ex); }
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception e)
        {
            // Unplugging ends the read with an I/O error: normal. So does a port that is reset or wakes up, sometimes with "aborted",
            // which looks as if we had cancelled it. Without a read nothing is heard any more. Anything else is worth knowing about.
            if (e is not (System.IO.IOException or ObjectDisposedException or OperationCanceledException)) App.Log(e);
            SignalDisconnect();
        }
    }

    private async Task PaceAsync(CancellationToken ct = default)
    {
        long wait = PaceMs - (Environment.TickCount64 - _lastSendTick);
        if (wait > 0) await Task.Delay((int)Math.Min(wait, PaceMs), ct == default ? _cts.Token : ct).ConfigureAwait(false);
    }

    private async Task SendRawAsync(byte[] payload, CancellationToken ct = default)
    {
        if (!StationProtocol.IsAllowed(payload))
            throw new InvalidOperationException($"Refused to send {Convert.ToHexString(payload)} to the base station.");
        var token = ct == default ? _cts.Token : ct;
        await PaceAsync(token).ConfigureAwait(false);
        var report = new byte[payload.Length + 1];
        report[0] = StationProtocol.Report;
        payload.CopyTo(report, 1);
        try { await _cmd.WriteAsync(report, token).ConfigureAwait(false); }
        finally { _lastSendTick = Environment.TickCount64; }
    }

    internal Task SendAsync(params byte[] payload) => SendAllAsync(0, CancellationToken.None, payload);
    internal Task SendAsync(CancellationToken ct, params byte[] payload) => SendAllAsync(0, ct, payload);

    /// <summary>Send commands with nothing else in between, waiting <paramref name="settleMs"/> after each.</summary>
    private async Task SendAllAsync(int settleMs, CancellationToken ct, params byte[][] payloads)
    {
        if (ReadOnlyReason != null) throw new StationUnavailableException("Settings are read-only: " + ReadOnlyReason);
        using var linked = ct.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct) : null;
        var token = linked?.Token ?? _cts.Token;
        await _io.WaitAsync(token).ConfigureAwait(false);
        try
        {
            foreach (var p in payloads)
            {
                await SendRawAsync(p, token).ConfigureAwait(false);
                if (settleMs > 0) await Task.Delay(settleMs, token).ConfigureAwait(false);
            }
        }
        finally { _io.Release(); }
    }

    /// <summary>Send a query and wait for the reply carrying the same opcode; null when none comes.</summary>
    public async Task<byte[]?> QueryAsync(byte opcode, int timeoutMs = 600)
    {
        if (!StationProtocol.IsQuery(opcode)) throw new InvalidOperationException($"{opcode:X2} is not a query.");
        await _io.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            await PaceAsync().ConfigureAwait(false); // before expecting anything: a late reply must not answer a query that isn't out yet
            bool overdue = _overdue.ContainsKey(opcode);
            var first = Expect(opcode);
            try
            {
                try { await SendRawAsync(new[] { opcode }).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { Heard(opcode, false); return null; } // a hung USB port
                catch (System.IO.IOException) { CountSilence(); throw; } // a stale handle, while the waiting read may never end
                var reply = await AwaitReply(first, timeoutMs).ConfigureAwait(false);
                if (reply != null && overdue)
                {
                    // This may be the answer to an earlier, timed-out query, holding values from before the last change.
                    // Replies carry no number, so give the real one a moment to arrive and prefer it.
                    var second = Expect(opcode);
                    reply = await AwaitReply(second, LateReplyMs).ConfigureAwait(false) ?? reply;
                    _overdue.TryRemove(opcode, out _);
                }
                Heard(opcode, reply != null);
                return reply;
            }
            finally { _pending.TryRemove(opcode, out _); }
        }
        finally { _io.Release(); }
    }

    private Task<byte[]> Expect(byte opcode)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[opcode] = tcs;
        return tcs.Task;
    }

    private async Task<byte[]?> AwaitReply(Task<byte[]> reply, int timeoutMs)
    {
        try { return await reply.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), _cts.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return null; }
    }

    private void Heard(byte opcode, bool answered)
    {
        if (answered) { _silence = 0; _everAnswered = true; return; }
        if (_cts.IsCancellationRequested) return;
        _overdue[opcode] = true;
        // After sleep, or with a hung USB port, writes can keep "succeeding" while nothing ever comes back.
        CountSilence();
    }

    private void CountSilence() { if (++_silence >= MaxSilence && _everAnswered) SignalDisconnect(); }

    // ---- High-level operations ---------------------------------------------------------

    /// <summary>One-shot check after S0ix resume: disconnects immediately if the HID handle went stale instead of waiting MaxSilence polls.</summary>
    public async Task<bool> ProbeOnResumeAsync()
    {
        try
        {
            var reply = await QueryAsync(StationProtocol.Station, 400).ConfigureAwait(false);
            if (reply != null) return true;
            if (!_cts.IsCancellationRequested && _everAnswered) SignalDisconnect();
            return false;
        }
        catch (System.IO.IOException)
        {
            if (!_cts.IsCancellationRequested) SignalDisconnect();
            return false;
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Who owns the dial. SteelSeries GG sets two flags while Sonar runs, "Sonar present" and software ChatMix, and the
    /// dial then mixes game and chat instead of changing the volume. On and off are sent in the order other projects
    /// document; the pause leaves the base station time to change mode before it hears anything else.
    /// Turning them on again hasn't been tried on real hardware by this project.
    /// </summary>
    public Task SetDialAsync(bool chatMix, CancellationToken ct = default) => chatMix
        ? SendAllAsync(300, ct, [StationProtocol.Sonar, 1], [StationProtocol.ChatMix, 1])
        : SendAllAsync(300, ct, [StationProtocol.ChatMix, 0], [StationProtocol.Sonar, 0]);

    /// <summary>Where the dial's game/chat mix stands: game and chat, as in the event. Other projects agree on the place; whoever asks checks the values.</summary>
    public async Task<(int Game, int Chat)?> ReadChatMixAsync() =>
        await QueryAsync(StationProtocol.Station, 400).ConfigureAwait(false) is { Length: > 0x15 } a && StationProtocol.OddLayout(null, a) == null ? (a[0x14], a[0x15]) : null;

    /// <summary>Battery levels (percent) and headset power state, from the 0xB0 status query.</summary>
    public async Task<(int Headset, int? Spare, bool Online, bool Charging, bool MicMuted, NoiseMode? Noise)?> ReadBatteryAsync()
    {
        var w = await QueryAsync(StationProtocol.Status, 400).ConfigureAwait(false);
        if (w == null || StationProtocol.OddLayout(w, null) != null) return null;
        return (BatteryPercent(w[0x06]), w[0x07] == 0 ? null : BatteryPercent(w[0x07]), IsOnline(w), w[0x0F] == 0x02, w[0x09] == 1,
            IsOnline(w) && w[0x0E] == 0x08 && w[0x08] != 0 && w[0x0A] <= 2 ? (NoiseMode)w[0x0A] : null); // as in ReadStateAsync
    }

    /// <summary>
    /// On and linked by radio. Byte 0F is the power state (2 charging by cable, 4 full, 8 on battery) and byte 0E the
    /// link (1 not paired, 2 searching, 4 paired but away, 8 linked): a headset that is off can still be charging.
    /// </summary>
    private static bool IsOnline(byte[] status) => status[0x0F] is 0x02 or 0x04 or 0x08 && status[0x0E] is not (0x01 or 0x02 or 0x04);

    public async Task<DeviceState> ReadStateAsync()
    {
        var s = new DeviceState { Firmware = _firmware };

        var w = await QueryAsync(StationProtocol.Status).ConfigureAwait(false);
        var a = await QueryAsync(StationProtocol.Station).ConfigureAwait(false);
        if (StationProtocol.OddLayout(w, a) != null)
        {
            // Once can be a garbled report; twice is a different layout.
            w = await QueryAsync(StationProtocol.Status).ConfigureAwait(false);
            a = await QueryAsync(StationProtocol.Station).ConfigureAwait(false);
        }
        if (StationProtocol.OddLayout(w, a) is string odd)
        {
            ReadOnlyReason = $"this base station responds differently than BaseDeck expects ({odd}).";
            App.Log($"PID {ProductId:X4}: unexpected layout ({odd}). B0={Hex(w)} 20={Hex(a)}");
            s.Responding = true;
            s.Firmware = _firmware ??= await ReadFirmwareAsync().ConfigureAwait(false);
            return s;
        }
        if (w != null && a != null) ReadOnlyReason = null;
        s.Responding = w != null || a != null;
        if (!s.Responding) return s;

        if (w != null && w.Length > 0x0F)
        {
            s.HeadsetBattery = BatteryPercent(w[0x06]);
            s.SpareBattery = w[0x07] == 0 ? null : BatteryPercent(w[0x07]);
            s.HeadsetOnline = IsOnline(w);
            s.HeadsetCharging = w[0x0F] == 0x02;
            s.MicMuted = w[0x09] == 1;
            // Until the headset has told its settings they read as 0, which most of them can really be. The transparency level can't.
            s.SettingsPending = s.HeadsetOnline && w[0x08] == 0;
            if (!s.SettingsPending)
            {
                s.TransparencyLevel = w[0x08];
                if (w[0x0E] == 0x08 && w[0x0A] <= 2) s.Noise = (NoiseMode)w[0x0A];
                s.MicLed = w[0x0B];
                s.AutoOff = w[0x0C];
                if (s.HeadsetOnline) ReadStation(s, w);
            }
        }

        if (a != null && a.Length > 0x12)
        {
            s.StationVolume = a[0x03];
            s.Gain = a[0x04];
            s.EqPreset = a[0x06];
            // All zeros would be -10 dB on every band. The base station can answer that before it knows better, so it isn't believed.
            if (a.AsSpan(0x07, HardwareEq.BandCount).ContainsAnyExcept((byte)0))
                s.CustomEq = Enumerable.Range(0, HardwareEq.BandCount).Select(i => HardwareEq.Decode(a[0x07 + i])).ToArray();
            s.MicVolume = a[0x11];
            s.Sidetone = a[0x12];
            s.StreamMix = StationProtocol.ReadMix(a);
            ReadStation(s, a);
        }

        var u = await QueryAsync(StationProtocol.SonarFlag).ConfigureAwait(false);
        if (u != null && u.Length > 0x07) { s.SonarModeOn = u[0x07] != 0; ReadStation(s, u); }

        s.Firmware = _firmware ??= await ReadFirmwareAsync().ConfigureAwait(false);
        return s;
    }
    private string? _firmware;

    private static void ReadStation(DeviceState s, byte[] reply)
    {
        foreach (var which in Enum.GetValues<StationSetting>())
            if (StationProtocol.Read(which, reply) is int v) s.Station[which] = v;
    }

    private static string Hex(byte[]? r) => r == null ? "none" : Convert.ToHexString(r.AsSpan(0, Math.Min(r.Length, 24)));

    private async Task<string?> ReadFirmwareAsync()
    {
        var f = await QueryAsync(StationProtocol.FirmwareVersion).ConfigureAwait(false);
        if (f is not { Length: > 2 }) return null;
        var text = System.Text.Encoding.ASCII.GetString(f, 2, f.Length - 2);
        var parts = Enumerable.Range(0, 4).Select(i => i * 12 < text.Length ? text.Substring(i * 12, Math.Min(12, text.Length - i * 12)).Trim('\0', ' ') : "")
                              .Where(p => p.Length > 0 && p.All(c => c >= 0x20 && c < 0x7F)).ToArray();
        return parts.Length > 0 ? string.Join(" · ", parts) : null;
    }

    public static int BatteryPercent(byte level) => (int)Math.Round(Math.Clamp((int)level, 0, 8) * 100 / 8.0);

    /// <summary>Write ten gains into the Custom slot and select it atomically under one I/O lock.</summary>
    public Task SetCustomEqAsync(IReadOnlyList<double> gains, CancellationToken ct = default)
    {
        if (gains.Count != HardwareEq.BandCount || !gains.All(double.IsFinite)) throw new ArgumentException("Ten finite gains expected.", nameof(gains));
        var p = new byte[1 + HardwareEq.BandCount];
        p[0] = StationProtocol.EqBands;
        for (int i = 0; i < HardwareEq.BandCount; i++) p[1 + i] = HardwareEq.Encode(gains[i]);
        return SendAllAsync(0, ct, [StationProtocol.EqSlot, StationProtocol.CustomSlot], p);
    }

    /// <summary>Persist current settings to the base station's flash. Go through <see cref="SaveSchedule"/>: flash wears.</summary>
    public Task SaveAsync(CancellationToken ct = default) => SendAsync(ct, StationProtocol.Save);

    public Task SelectEqPresetAsync(int slot, CancellationToken ct = default) => SendAsync(ct, StationProtocol.EqSlot, checked((byte)slot));
    public Task SetNoiseModeAsync(NoiseMode mode, CancellationToken ct = default) => SendAsync(ct, StationProtocol.Noise, (byte)mode);
    public Task SetTransparencyAsync(int level) => SendAsync(StationProtocol.Transparency, (byte)Math.Clamp(level, 1, 10));

    public Task SetGainAsync(bool high) => SendAsync(StationProtocol.Gain, (byte)(high ? 2 : 1));
    public Task SetSidetoneAsync(int level, CancellationToken ct = default) => SendAsync(ct, StationProtocol.Sidetone, (byte)Math.Clamp(level, 0, 3));
    public Task SetMicVolumeAsync(int level) => SendAsync(StationProtocol.MicVolume, (byte)Math.Clamp(level, 1, 10));
    public Task SetMicLedAsync(int level) => SendAsync(StationProtocol.MicLed, (byte)Math.Clamp(level, 1, 10));
    public Task SetAutoOffAsync(int index) => SendAsync(StationProtocol.AutoOff, (byte)Math.Clamp(index, 0, 6));

    // ---- The base station's own settings and screen ------------------------------------------

    /// <summary>Refused, not adjusted, when the value isn't one the base station knows.</summary>
    public Task SetStationAsync(StationSetting which, int value) => SendAsync((byte)which, checked((byte)value));

    /// <summary>Change some of the stream mix. One command sets all of it, so the rest is read first and sent back as it is.</summary>
    /// <returns>What it is now.</returns>
    public async Task<StreamMix> SetStreamMixAsync(int? main, int? aux, int? mic)
    {
        var a = await QueryAsync(StationProtocol.Station).ConfigureAwait(false) ?? throw new System.IO.IOException("The base station didn't respond.");
        if (StationProtocol.OddLayout(null, a) != null || StationProtocol.ReadMix(a) is not { } now) throw new System.IO.IOException("The base station returned an unexpected reply.");
        var wanted = now with { Main = main ?? now.Main, Aux = aux ?? now.Aux, Mic = mic ?? now.Mic };
        if (wanted != now)
            await SendAsync(StationProtocol.Mix, checked((byte)wanted.Main), (byte)wanted.Unused, checked((byte)wanted.Aux), checked((byte)wanted.Mic)).ConfigureAwait(false);
        return wanted;
    }

    /// <summary>Is its screen one that can be turned off with <see cref="BlackScreenAsync"/>?</summary>
    public bool HasScreen => StationProtocol.HasScreen(_cmd.Info);

    /// <summary>
    /// Make the screen black, until <see cref="GiveScreenBackAsync"/> or until the base station draws something itself.
    /// It has no command for "off", and its lowest brightness still glows.
    /// </summary>
    public Task BlackScreenAsync() => BlackScreenAsync(CancellationToken.None);

    public async Task BlackScreenAsync(CancellationToken ct)
    {
        if (ReadOnlyReason != null) throw new StationUnavailableException("Settings are read-only: " + ReadOnlyReason);
        using var linked = ct.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct) : null;
        var token = linked?.Token ?? _cts.Token;
        await _io.WaitAsync(token).ConfigureAwait(false); // both halves with nothing in between
        try { foreach (var half in StationProtocol.BlackScreen(_cmd.Info.FeatureLength)) await SendFeatureAsync(half, token).ConfigureAwait(false); }
        finally { _io.Release(); }
    }

    private async Task SendFeatureAsync(byte[] report, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (Volatile.Read(ref _disconnected) != 0) throw new System.IO.IOException("The base station is disconnected.");
            if (!StationProtocol.IsAllowedFeature(_cmd.Info, report)) throw new InvalidOperationException("Refused to send this feature report to the base station.");
            await PaceAsync(token).ConfigureAwait(false);
            try { await _cmd.SetFeatureAsync(report, token).ConfigureAwait(false); return; }
            catch (System.IO.IOException) when (attempt < 3 && Volatile.Read(ref _disconnected) == 0 && !token.IsCancellationRequested) { } // other projects see a picture refused now and then
            finally { _lastSendTick = Environment.TickCount64; }
        }
    }

    /// <summary>The base station shows its own screen again.</summary>
    public Task GiveScreenBackAsync(CancellationToken ct = default) => SendAsync(ct, StationProtocol.ScreenBack);

    /// <summary>Volume (raw 0 = max … 56 = min, moved by the headset dial and the base-station knob) and the settings in the same reply.</summary>
    public async Task<(int Volume, int Gain, int EqSlot, int MicVolume, int Sidetone)?> ReadStationAsync()
    {
        var a = await QueryAsync(StationProtocol.Station, 400).ConfigureAwait(false);
        if (a == null || StationProtocol.OddLayout(null, a) != null) return null;
        return (a[0x03], a[0x04], a[0x06], a[0x11], a[0x12]);
    }

    /// <summary>Headphone volume, raw 0 (max) … 56 (min): the same control as the knob.</summary>
    public Task SetStationVolumeAsync(int raw) => SendAsync(StationProtocol.Volume, (byte)Math.Clamp(raw, 0, VolumeSteps));

    public void Dispose()
    {
        Interlocked.Exchange(ref _disconnected, 1);
        _cts.Cancel();
        CancelPending();
        _cmd.Dispose();
        _events?.Dispose();
    }
}

using System.Collections.Concurrent;
using System.IO;
using BaseDeck.Eq;
using BaseDeck.Hid;

namespace BaseDeck.Device.Models;

/// <summary>
/// In-memory headsets for `--demo=name` and the tests. They answer with the replies real ones were seen to give, as far as any
/// were published; the rest is marked as made up from the documented layout.
/// </summary>
internal sealed class SimulatedHeadset
{
    private readonly Channel _cmd, _events;
    public HeadsetModel Model { get; }
    /// <summary>Replies by question, from the opcode on. No entry: it doesn't answer.</summary>
    public ConcurrentDictionary<string, byte[]> Replies { get; } = new();
    /// <summary>Everything written, with the report id.</summary>
    public ConcurrentQueue<byte[]> Written { get; } = new();
    public IReadOnlyList<string> Paths { get; }

    // How it misbehaves.
    public int ReplyDelayMs = 2, Copies = 1;
    public Func<byte[], byte[]>? Corrupt;
    public bool FeatureStartsWithReportId, FeatureFails, FailWrites, InUse, PulledOutWhileOpening;

    public SimulatedHeadset(HeadsetModel model, params string[] replies)
    {
        Model = model;
        var f = model.Family;
        string at = $@"\\?\hid#vid_1038&pid_{model.Id:x4}&";
        _cmd = new(this, new($"{at}{f.Interface}&col01#7&1a2b3c4d&0&0000#", NovaProDevice.VendorId, model.Id, 0xFFC0, 1, f.Length, f.Length, f.Queries.Any(q => q.Feature) ? 1036 : 0, 0x0112));
        _events = new(this, new($"{at}{f.EventInterface}&col02#7&5e6f7a8b&0&0001#", NovaProDevice.VendorId, model.Id, 0xFF00, 1, f.Length, 0, 0));
        Paths = f.EventInterface == null ? [_cmd.Info.Path] : [_cmd.Info.Path, _events.Info.Path];
        foreach (var r in replies) Answer(Convert.FromHexString(r.Replace(" ", "")));
    }

    /// <summary>From now on, this is the reply to the question it starts with.</summary>
    public void Answer(byte[] reply)
    {
        var q = Model.Family.Queries.First(q => q.Answers(reply));
        Replies[Convert.ToHexString(q.Payload)] = reply;
    }

    public void Answer(string hex) => Answer(Convert.FromHexString(hex.Replace(" ", "")));

    public HidDeviceInfo? Info(string path) => path == _cmd.Info.Path ? _cmd.Info : path == _events.Info.Path ? _events.Info : null;

    public IHidChannel Open(HidDeviceInfo info)
    {
        if (InUse) throw new System.ComponentModel.Win32Exception(5);
        var c = (info.Path == _cmd.Info.Path ? _cmd : _events).Reopen();
        if (PulledOutWhileOpening) c.Close();
        return c;
    }

    public void Unplug() { _cmd.Close(); _events.Close(); }

    /// <summary>Windows ends a waiting read by itself, as it can when the port is reset or the PC wakes up.</summary>
    public void AbortReads(bool events) => (events ? _events : _cmd).Abort();

    /// <summary>It reports something by itself, on the interface for that.</summary>
    public void Push(params byte[] d) => _events.Deliver(Full(Model.Family.EventReport, d));
    /// <summary>The same in a report that is no longer than what it says.</summary>
    public void PushShort(params byte[] d) => _events.Deliver([Model.Family.EventReport, .. d]);

    /// <summary>A reply nobody here asked for, as when GG is running.</summary>
    public void PushReply(params byte[] d) => _cmd.Deliver(Full(Model.Family.Report, d));

    private byte[] Full(byte report, byte[] d, int length = 0)
    {
        var r = new byte[length > 0 ? length : Model.Family.Length];
        r[0] = report;
        d.CopyTo(r, 1);
        return r;
    }

    private byte[] _feature = [];

    // How it takes commands. What the real ones do is only known from other projects' notes; this is what those say.
    /// <summary>Every command, from the opcode on.</summary>
    public ConcurrentQueue<byte[]> Commands { get; } = new();
    /// <summary>Takes a command in and does nothing with it.</summary>
    public bool IgnoresCommands;
    /// <summary>Windows reports an error for every command, while questions are still answered.</summary>
    public bool RefusesCommands;
    /// <summary>Instead of the usual effect.</summary>
    public Action<byte[]>? OnCommand;

    private void Obey(byte[] d)
    {
        Commands.Enqueue(d);
        if (OnCommand != null) { OnCommand(d); return; }
        if (IgnoresCommands) return;
        if (Places(Model.Family.Name).FirstOrDefault(p => p.Opcode == d[0]) is { Question: { } question } at && Replies.TryGetValue(question, out var reply))
        {
            var changed = (byte[])reply.Clone();
            if (at.Switch > 0) { changed[at.Switch] = d[1]; changed[at.Value] = d[2]; }
            else changed[at.Value] = d[1];
            Replies[question] = changed;
        }
        void Copy(string question, int to, ReadOnlySpan<byte> bytes) { if (Replies.TryGetValue(question, out var old)) { var n = new byte[Math.Max(old.Length, to + bytes.Length)]; old.CopyTo(n, 0); bytes.CopyTo(n.AsSpan(to)); Replies[question] = n; } }
        switch (Model.Family.Name, d[0])
        {
            case ("Nova Pro wired", 0x33): Copy("20", 6, d.AsSpan(1, 10)); break;
            case ("Nova Elite" or "Nova Pro Omni", 0x1B): Copy("20", 1, d.AsSpan(1 + 1 + 6 + 61, 60)); break;
            case ("Nova 7, second generation", 0x33): Copy("3200", 2, d.AsSpan(2, 60)); break;
            case ("Nova 7, second generation", 0xA7): Copy("A600", 2, d.AsSpan(2, 34)); break;
            case ("Nova 5" or "Nova 3 Wireless", 0x33): Copy("20", 1, d.AsSpan(1, 60)); break;
        }
    }

    /// <summary>Where the replies hold what a command sets, and the switch in front of it if there is one. Written down apart from the decoders, so that the two check each other.</summary>
    private static (byte Opcode, string Question, int Value, int Switch)[] Places(string family) => family switch
    {
        "Nova Pro wired" => [(0x27, "20", 3, 0), (0x2E, "20", 5, 0), (0x37, "20", 16, 0), (0x39, "20", 17, 0), (0x43, "20", 18, 0), (0x85, "80", 2, 0)],
        "Nova Elite" or "Nova Pro Omni" =>
        [
            (0xB2, "B0", 1, 0), (0xB3, "B0", 2, 0), (0xB9, "B0", 7, 0), (0xBD, "B0", 9, 0), (0xBF, "B0", 10, 0), (0xC1, "B0", 11, 0), (0xB8, "B0", 15, 0),
            (0x27, "20", 143, 0), (0x37, "20", 145, 0), (0x43, "20", 147, 0), (0x38, "20", 146, 169), (0x39, "20", 170, 171), (0x3C, "20", 165, 164), (0x85, "80", 2, 0),
        ],
        "Nova 7, second generation" => [(0x37, "20", 1, 0), (0x39, "20", 2, 0), (0x3A, "20", 3, 0), (0xA3, "A0", 1, 0), (0xAE, "A0", 2, 0), (0xB2, "B0", 7, 0), (0xB3, "B0", 8, 0)],
        "Nova 5" or "Nova 3 Wireless" => [(0x37, "20", 61, 0), (0x39, "20", 62, 0), (0x27, "20", 63, 0), (0xA3, "A0", 1, 0), (0xAE, "A0", 2, 0)],
        _ => [], // the others can't tell
    };

    private void Handle(byte[] report, bool feature = false)
    {
        Written.Enqueue(report);
        if (Written.Count > 1000) Written.TryDequeue(out _);
        if (feature || !Model.Family.Queries.Any(q => report.AsSpan(1).StartsWith(q.Payload) && !report.AsSpan(1 + q.Payload.Length).ContainsAnyExcept((byte)0))) { Obey(report[1..]); return; }
        var q = Model.Family.Queries.FirstOrDefault(q => q.Answers(report.AsSpan(1)));
        if (q == null || !Replies.TryGetValue(Convert.ToHexString(q.Payload), out var reply)) return;
        if (Corrupt != null) reply = Corrupt((byte[])reply.Clone());
        if (q.Feature) { _feature = reply; return; }
        _ = Task.Delay(ReplyDelayMs).ContinueWith(_ => { for (int i = 0; i < Copies; i++) PushReply(reply); }, TaskScheduler.Default);
    }

    private sealed class Channel(SimulatedHeadset owner, HidDeviceInfo info) : IHidChannel
    {
        private System.Threading.Channels.Channel<byte[]> _in = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        public HidDeviceInfo Info => info;

        public Channel Reopen() { _in = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(); return this; }
        public void Deliver(byte[] report) => _in.Writer.TryWrite(report);
        public void Close() => _in.Writer.TryComplete(new IOException("The device is not connected."));
        public void Abort() => _in.Writer.TryComplete(new OperationCanceledException());

        public Task WriteAsync(byte[] report, CancellationToken ct)
        {
            if (owner.FailWrites || _in.Reader.Completion.IsCompleted) return Task.FromException(new IOException("The device is not connected."));
            var full = new byte[info.OutputLength];
            report.CopyTo(full, 0);
            if (owner.RefusesCommands && !owner.Model.Family.MayAsk(report.AsSpan(1))) return Task.FromException(new IOException("A device attached to the system is not functioning."));
            owner.Handle(full);
            return Task.CompletedTask;
        }

        public Task SetFeatureAsync(byte[] report, CancellationToken ct)
        {
            if (owner.FailWrites || _in.Reader.Completion.IsCompleted) return Task.FromException(new IOException("The device is not connected."));
            if (owner.RefusesCommands) return Task.FromException(new IOException("Windows couldn't send the report (error 31)."));
            if (report.Length != info.FeatureLength) return Task.FromException(new IOException("This isn't the device that was opened."));
            owner.Handle(report, feature: true);
            return Task.CompletedTask;
        }

        public async Task<byte[]> ReadAsync(CancellationToken ct)
        {
            try { return await _in.Reader.ReadAsync(ct).ConfigureAwait(false); }
            catch (System.Threading.Channels.ChannelClosedException e) { throw new IOException(e.Message); }
        }

        public Task<byte[]?> GetFeatureAsync(byte reportId)
        {
            if (owner.FeatureFails) return Task.FromResult<byte[]?>(null);
            var r = new byte[info.FeatureLength];
            owner._feature.CopyTo(r, owner.FeatureStartsWithReportId ? 1 : 0);
            if (owner.FeatureStartsWithReportId) r[0] = reportId;
            return Task.FromResult<byte[]?>(r);
        }

        public void Dispose() => _in.Writer.TryComplete();
    }

    // ---- The ones to try -----------------------------------------------------------------------

    private static HeadsetModel M(ushort id) => HeadsetModels.Find(id)!;
    private static string Hex(params byte[] d) => Convert.ToHexString(d);
    private static string Text(string head, int width, params string[] parts) => head + string.Concat(parts.Select(p => Hex(EqFormat.Name(p, width + 1)[..width])));

    /// <summary>Ten bands with these gains, in a family's own form.</summary>
    private static string Bands(EqFormat format, params double[] gains) =>
        Hex(format.Encode(gains.Select((g, i) => new ParametricBand(FilterType.Peaking, HardwareEq.Frequencies[i], g, HardwareEq.BandQ)).ToArray()));

    private static readonly EqFormat HalfDb = new(true, 1, 5), Tenths = new(false, 0, 6);
    private const string FlatGen2 = "2000010086054000010086057D0001008605FA0001008605F40101008605E80301008605D00701008605A00F01008605401F01008605803E01008605";

    /// <summary>The sound settings of an Elite or Omni. The layout is known from real replies, but none was published in full: made up.</summary>
    private static string BaseSettings(bool elite)
    {
        var d = new byte[256];
        d[0] = 0x20;
        Convert.FromHexString(Bands(Tenths, 3, 2, 1, 0, -1, 0, 1, 2, 2, 1)).CopyTo(d, 1);
        d[142] = 17; d[145] = 7; d[146] = 3; d[147] = 1; d[148] = 4; d[151] = d[152] = 100; d[164] = 1; d[165] = 2; d[166] = 1; d[169] = 1;
        if (elite) { d[170] = 2; d[171] = 0; }
        return Hex(d);
    }

    /// <summary>By the name after `--demo=`.</summary>
    public static readonly (string Name, Func<SimulatedHeadset> Create)[] Demos =
    [
        ("prowired", () => new(M(0x12CB), "20 00 1c 02 00 00 14 14 14 14 14 14 14 14 14 14 0a 02 01 64 5b 64 00 64 64", "80 03 08 05" /* made up */,
            Text("10", 12, "02.04.00", "01.10.08", "00.28.00"))),
        ("elite", () => new(M(0x2270), "b0 00 00 01 00 37 64 09 00 00 01 05 00 08 08 03", "80 05 01 01 00 00 01 01 02 01", BaseSettings(true),
            Text("10", 12, "0001.025.000", "0001.025.000"))),
        ("omni", () => new(M(0x2290), "b0 00 00 01 00 3f 62 08 01 02 0a 05 00 08 08 03", "80 03 0a 01 00 00 01 01 04 01 02", BaseSettings(false), Text("10", 12, "1.32.0", "1.32.0"))),
        ("nova7", () => new(M(0x2206), "B0 03 03 03 64 64 00 00 00 2E 30 30")),
        ("nova7gen2", () => new(M(0x22A1), "B0 03 64 03 63 64 00 00 01 00", "20 05 01 00" /* this and the next: made up */, "A0 1E 02", "32 00" + FlatGen2, "A6 00 00 46 6C 61 74")),
        ("nova7white", () => new(M(0x2258), "B0 03 03 03 64 64" /* made up: nobody has published one */)),
        ("nova5", () => new(M(0x2232), "B0 03 03 2F 03 00", "20" + Bands(HalfDb, -5, -3, -1, 0, 1, 2, 4, 6, 3, 0) + "0A 03 01" /* made up, within values seen */, "A0 1E 04")),
        ("nova5x", () => new(M(0x2253), "B0 03 02 42 01 64", "20" + Bands(HalfDb, 4, 3, 1, 0, 0, 0, 1, 2, 2, 1) + "0A 00 00" /* made up */, "A0 1E 04")),
        ("nova3wireless", () => new(M(0x226D), "B0 03 02 47 03 64 64",
            "20 1f00010082053e00010082057d0001008205fa0001008205f40101008205e80301008205d00701008205a00f01008205401f01008205803e01008205 0a 05 01", "A0 1E 00 00 01", "52 00 00" /* made up */)),
        ("nova3", () => new(M(0x12EC))),
    ];

    public static SimulatedHeadset Demo(string name) => Demos.First(d => d.Name == name).Create();
}

/// <summary>A PC with these headsets plugged in, and other things that are only there to be left alone.</summary>
internal sealed class SimulatedBus(params SimulatedHeadset[] headsets) : IHidBus
{
    public List<SimulatedHeadset> Headsets { get; } = [.. headsets];
    public List<string> OtherPaths { get; } = new();
    /// <summary>Every path that was opened, even without rights.</summary>
    public ConcurrentQueue<string> Touched { get; } = new();

    /// <summary>A device with four collections on each interface, like the ones that must not be opened.</summary>
    public void Add(ushort id)
    {
        foreach (var i in new[] { "mi_00", "mi_03", "mi_04", "mi_05" }) OtherPaths.Add($@"\\?\hid#vid_1038&pid_{id:x4}&{i}&col01#7&1&0&0000#");
    }

    private List<SimulatedHeadset> Now { get { lock (Headsets) return [.. Headsets]; } }

    public void Swap(params SimulatedHeadset[] now) { lock (Headsets) { Headsets.Clear(); Headsets.AddRange(now); } }

    public IReadOnlyList<string> Paths(ushort vendorId) => [.. Now.SelectMany(h => h.Paths), .. OtherPaths];

    public HidDeviceInfo? Query(string path)
    {
        Touched.Enqueue(path);
        return Now.Select(h => h.Info(path)).FirstOrDefault(i => i != null);
    }

    public IHidChannel Open(HidDeviceInfo info, bool readOnly)
    {
        Touched.Enqueue(info.Path);
        return Now.First(h => h.Info(info.Path) != null).Open(info);
    }
}

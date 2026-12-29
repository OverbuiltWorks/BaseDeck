using System.Collections.Concurrent;
using System.IO;
using BaseDeck.Hid;

namespace BaseDeck.Device;

/// <summary>
/// An in-memory base station that answers the same commands as the real one, for `--demo` and the tests.
/// The tests also use it to misbehave: late, lost or nonsense replies, failed writes, unplugging.
/// </summary>
internal sealed class SimulatedStation
{
    private readonly object _lock = new();
    private readonly Channel _cmd, _events;

    // What the station holds.
    public int Volume = 28;                 // raw, 0 = max … 56 = min
    public int Gain = 2, EqSlot = 4, MicVolume = 7, Sidetone = 1;
    public byte[] Eq = [24, 23, 21, 20, 19, 20, 22, 23, 22, 21];
    public int Noise = 2, Transparency = 6, MicLed = 7, AutoOff = 5;
    public int Battery = 6, Spare = 8;      // eighths
    public bool HeadsetOn = true, Charging, MicMuted;
    public bool SonarMode, ChatMix;
    public int MixGame = 100, MixChat = 100;
    public byte Link = 0x08;                // radio: 8 linked, 4 paired but away
    public bool Echo;                       // does it report the computer's own changes as events?
    public string Firmware = "0000.003.082";
    public int Brightness = 8, DimTimer = 2, HomeScreen, LineOut = 1, BluetoothAtPowerUp = 1, CallSound = 1, WirelessMode;
    public byte[] StreamMix = [100, 0, 80, 60];

    // How it misbehaves.
    public Func<byte, int>? ReplyDelayMs;   // by opcode; -1 = never answers
    public Func<byte, byte[], byte[]>? Corrupt; // (opcode, reply) → reply
    public bool FailWrites;
    public byte? FailCommand;                  // writes of this command fail
    public bool HangWrites;                 // every write times out, as on a stuck USB port
    public int WriteMs;                     // how long a write takes, also one that times out
    public int FailPictures;                // this many feature reports are refused

    /// <summary>Every report written, without the report id and trailing zeros' meaning removed: [opcode, args…].</summary>
    public ConcurrentQueue<(long Tick, byte[] Payload)> Written { get; } = new();
    public int Saves;
    /// <summary>What happened to the screen: "left" and "right" halves drawn, "back" to its own.</summary>
    public ConcurrentQueue<string> ScreenLog { get; } = new();
    /// <summary>The computer's picture; null while the base station shows its own screen.</summary>
    public bool[,]? Picture;
    public bool Dark => Picture is { } p && !p.Cast<bool>().Any(lit => lit);

    public SimulatedStation(ushort productId = 0x12E0, int featureLength = 1024)
    {
        _cmd = new Channel(this, new HidDeviceInfo("sim-cmd", NovaProDevice.VendorId, productId, 0xFFC0, 1, 64, 64, featureLength));
        _events = new Channel(this, new HidDeviceInfo("sim-events", NovaProDevice.VendorId, productId, 0xFF00, 1, 64, 0, 0));
    }

    public NovaProDevice Open() => new(_cmd.Reopen(), _events.Reopen());
    internal IHidChannel OpenCmdForTest() => _cmd.Reopen();

    /// <summary>The USB cable is pulled: reads end, writes fail.</summary>
    public void Unplug() { _cmd.Close(); _events.Close(); }

    /// <summary>Windows ends a waiting read by itself, as it can when the port is reset or the PC wakes up. Nobody here asked for that.</summary>
    public void AbortReads(bool events) => (events ? _events : _cmd).Abort();

    /// <summary>The station pushes an event, e.g. the knob (0x25) or noise control (0xBD).</summary>
    public void Push(params byte[] opcodeAndArgs)
    {
        var r = new byte[64];
        r[0] = 0x07;
        opcodeAndArgs.CopyTo(r, 1);
        _events.Deliver(r);
    }

    public void TurnKnob(int raw) { lock (_lock) Volume = raw; Push(0x25, (byte)raw); }

    /// <summary>Draws like the real one, whatever is in the picture; that only black is sent is checked before it gets here.</summary>
    internal void Draw(byte[] r)
    {
        lock (_lock)
        {
            Picture ??= new bool[128, 64];
            for (int x = 0; x < 64; x++)
                for (int y = 0; y < 64; y++)
                    Picture[r[2] + x, y] = (r[StationProtocol.PixelAt(x, y).Byte] >> StationProtocol.PixelAt(x, y).Bit & 1) != 0;
        }
        ScreenLog.Enqueue(r[2] == 0 ? "left" : "right");
    }
    /// <summary>The dial is turned: it moves the game/chat mix only in that mode.</summary>
    public void TurnMix(int game, int chat) { if (!ChatMix) return; lock (_lock) { MixGame = game; MixChat = chat; } Push(0x45, (byte)game, (byte)chat); }

    private void Handle(byte[] report)
    {
        var p = report[1..];
        Written.Enqueue((Environment.TickCount64, p));
        if (Written.Count > 10_000) Written.TryDequeue(out _); // a demo can run for days
        byte[]? reply = null;
        lock (_lock)
        {
            switch (p[0])
            {
                case 0x25: Volume = p[1]; break;
                case 0x27: Gain = p[1]; break;
                case 0x2E: EqSlot = p[1]; break;
                case 0x33: Eq = p[1..11]; break;
                case 0x37: MicVolume = p[1]; break;
                case 0x39: Sidetone = p[1]; break;
                case 0x49: ChatMix = p[1] != 0; break;
                case 0x8D: SonarMode = p[1] != 0; break;
                case 0xB9: Transparency = p[1]; break;
                case 0xBD: Noise = p[1]; break;
                case 0xBF: MicLed = p[1]; break;
                case 0xC1: AutoOff = p[1]; break;
                case 0x09: Saves++; break;
                case 0x43: LineOut = p[1]; break;
                case 0x47: StreamMix = p[1..5]; break;
                case 0x83: DimTimer = p[1]; break;
                case 0x85: Brightness = p[1]; break;
                case 0x89: HomeScreen = p[1]; break;
                case 0xB2: BluetoothAtPowerUp = p[1]; break;
                case 0xB3: CallSound = p[1]; break;
                case 0xC3: WirelessMode = p[1]; break;
                case 0x95: Picture = null; ScreenLog.Enqueue("back"); break;
                case 0xB0:
                    reply = Reply(0xB0);
                    reply[0x06] = (byte)Battery; reply[0x07] = (byte)Spare; reply[0x08] = (byte)Transparency;
                    reply[0x09] = (byte)(MicMuted ? 1 : 0); reply[0x0A] = (byte)Noise; reply[0x0B] = (byte)MicLed;
                    reply[0x0C] = (byte)AutoOff; reply[0x0E] = HeadsetOn ? Link : (byte)0x04;
                    reply[0x0F] = (byte)(!HeadsetOn ? 0x01 : Charging ? 0x02 : 0x08);
                    reply[0x02] = (byte)BluetoothAtPowerUp; reply[0x03] = (byte)CallSound; reply[0x0D] = (byte)WirelessMode;
                    break;
                case 0x20:
                    reply = Reply(0x20);
                    reply[0x03] = (byte)Volume; reply[0x04] = (byte)Gain; reply[0x06] = (byte)EqSlot;
                    Eq.CopyTo(reply, 0x07);
                    reply[0x11] = (byte)MicVolume; reply[0x12] = (byte)Sidetone;
                    reply[0x13] = (byte)LineOut; reply[0x14] = (byte)MixGame; reply[0x15] = (byte)MixChat; StreamMix.CopyTo(reply, 0x16);
                    break;
                case 0x80:
                    reply = Reply(0x80);
                    reply[0x02] = (byte)DimTimer; reply[0x03] = (byte)Brightness; reply[0x05] = (byte)HomeScreen; reply[0x07] = (byte)(SonarMode ? 1 : 0);
                    break;
                case 0x10: reply = Reply(0x10); System.Text.Encoding.ASCII.GetBytes(Firmware).CopyTo(reply, 2); break;
            }
        }
        if (reply == null)
        {
            if (Echo && p[0] == 0x33) for (byte i = 0; i < 10; i++) Push(0x31, (byte)(i + 1), p[1 + i]);
            else if (Echo && p[0] != 0x09) Push(p[..4]);
            return;
        }
        if (Corrupt != null) reply = Corrupt(p[0], reply);
        int delay = ReplyDelayMs?.Invoke(p[0]) ?? 2;
        if (delay < 0) return;
        _ = Task.Delay(delay).ContinueWith(_ => _cmd.Deliver(reply), TaskScheduler.Default);
    }

    private static byte[] Reply(byte opcode)
    {
        var r = new byte[64];
        r[0] = 0x06; r[1] = opcode;
        return r;
    }

    private sealed class Channel(SimulatedStation owner, HidDeviceInfo info) : IHidChannel
    {
        private System.Threading.Channels.Channel<byte[]> _in = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        public HidDeviceInfo Info => info;

        public Channel Reopen() { _in = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(); return this; }
        public void Deliver(byte[] report) => _in.Writer.TryWrite(report);
        public void Close() => _in.Writer.TryComplete(new IOException("The device is not connected."));
        public void Abort() => _in.Writer.TryComplete(new OperationCanceledException());

        public async Task WriteAsync(byte[] report, CancellationToken ct)
        {
            if (owner.WriteMs > 0) await Task.Delay(owner.WriteMs, ct).ConfigureAwait(false);
            if (owner.HangWrites) throw new OperationCanceledException();
            if (owner.FailWrites || (owner.FailCommand is { } op && report[1] == op) || _in.Reader.Completion.IsCompleted) throw new IOException("The device is not connected.");
            var full = new byte[64];
            report.CopyTo(full, 0);
            owner.Handle(full);
        }

        public async Task SetFeatureAsync(byte[] report, CancellationToken ct)
        {
            if (owner.WriteMs > 0) await Task.Delay(owner.WriteMs, ct).ConfigureAwait(false);
            if (owner.HangWrites || owner.FailWrites || owner.FailPictures-- > 0 || _in.Reader.Completion.IsCompleted) throw new IOException("The device is not connected.");
            owner.Draw(report);
        }

        public async Task<byte[]> ReadAsync(CancellationToken ct)
        {
            try { return await _in.Reader.ReadAsync(ct).ConfigureAwait(false); }
            catch (System.Threading.Channels.ChannelClosedException e) { throw new IOException(e.Message); }
        }

        public void Dispose() => _in.Writer.TryComplete();
    }
}

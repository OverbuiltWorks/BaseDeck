using System.Collections.Concurrent;
using System.IO;
using BaseDeck.Device;
using BaseDeck.Hid;

namespace BaseDeck.Tests;

/// <summary>
/// A base station that, unlike <see cref="SimulatedStation"/>, has flash and forgets the rest without power, and that checks
/// each command as it arrives. It misbehaves by chance: late, lost, doubled and garbled answers, writes that fail or hang.
/// </summary>
internal sealed class ChanceStation
{
    /// <summary>What it holds: by command, one value each.</summary>
    internal sealed record Held
    {
        public int Volume = 28, Gain = 2, Slot = 4, MicVolume = 7, Sidetone = 1, Noise = 2, Transparency = 6, MicLed = 7, AutoOff = 5;
        public byte[] Eq = [24, 23, 21, 20, 19, 20, 22, 23, 22, 27];
        public int LineOut = 1, DimTimer = 2, Brightness = 8, Home, Bluetooth = 1, CallSound = 1, Wireless;
        public byte[] StreamMix = [100, 0, 80, 60];
        public Held Copy() => this with { Eq = (byte[])Eq.Clone(), StreamMix = (byte[])StreamMix.Clone() };
        public override string ToString() => $"eq {string.Join(' ', Eq)} slot {Slot} noise {Noise} side {Sidetone} vol {Volume} gain {Gain} mic {MicVolume} tr {Transparency} led {MicLed} off {AutoOff}";
        public string Kept => $"{string.Join(' ', Eq)}|{Slot}|{Noise}|{Sidetone}|{Gain}|{MicVolume}|{Transparency}|{MicLed}|{AutoOff}|{LineOut}|{DimTimer}|{Brightness}|{Home}|{Bluetooth}|{CallSound}|{Wireless}|{string.Join(' ', StreamMix)}";
    }

    internal readonly object Lock = new();
    internal Held Now = new(), Flash = new();
    internal bool Sonar, ChatMix, Dark, Drawn;
    internal int MixGame = 100, MixChat = 100, Battery = 6, Spare = 8;
    internal bool HeadsetOn = true, Charging, MicMuted, Echo;
    internal long ZeroUntil; // real ticks: right after linking the headset's settings still read as zero

    // Faults, in parts of a thousand.
    internal int Late, Lost, Double, Garble, FailWrite, HangWrite, FailPicture;
    internal Random Random = new(1);

    internal readonly ConcurrentQueue<string> Wrong = new();
    internal Action<byte[], Held>? Before; // each command, before it takes effect
    internal long Commands, Queries, Pictures;
    internal readonly ConcurrentQueue<(long At, string What)> Log = new();

    private Pipe? _cmd, _events;

    internal NovaProDevice Open()
    {
        lock (Lock)
        {
            _cmd = new(this, new HidDeviceInfo("chance-cmd", NovaProDevice.VendorId, 0x12E0, 0xFFC0, 1, 64, 64, 1024));
            _events = new(this, new HidDeviceInfo("chance-events", NovaProDevice.VendorId, 0x12E0, 0xFF00, 1, 64, 0, 0));
            return new(_cmd, _events);
        }
    }

    internal void Unplug(bool powerLost)
    {
        lock (Lock)
        {
            if (powerLost)
            {
                // Noise control and the like live in the headset and stay.
                Now = Flash.Copy() with { Noise = Now.Noise, Transparency = Now.Transparency, Sidetone = Now.Sidetone, MicLed = Now.MicLed, AutoOff = Now.AutoOff, MicVolume = Now.MicVolume, Volume = Now.Volume };
                Sonar = ChatMix = Dark = Drawn = false;
            }
            _cmd?.Close(); _events?.Close();
        }
        Note(powerLost ? "POWER LOST" : "UNPLUGGED");
    }

    internal void Note(string what) { Log.Enqueue((Environment.TickCount64, what)); if (Log.Count > 4000) Log.TryDequeue(out _); }

    internal void Push(params byte[] p) { var r = new byte[64]; r[0] = 7; p.CopyTo(r, 1); _events?.Deliver(r); }

    private bool Chance(int perThousand) { lock (Random) return perThousand > 0 && Random.Next(1000) < perThousand; }
    private int Pick(int from, int to) { lock (Random) return Random.Next(from, to); }

    private void Handle(byte[] report)
    {
        var p = report[1..];
        byte[] exact = p[0] switch { 0x33 => p[..11], 0x47 => p[..5], 0x09 or 0x95 or 0xB0 or 0x20 or 0x80 or 0x10 => p[..1], _ => p[..2] };
        if (report[0] != 6 || !StationProtocol.IsAllowed(exact) || p[exact.Length..].Any(b => b != 0)) Wrong.Enqueue("not allowed: " + Convert.ToHexString(report));
        bool query = StationProtocol.IsQuery(p[0]);
        byte[]? reply = null;
        lock (Lock)
        {
            if (query) Queries++;
            else { Commands++; Note(Convert.ToHexString(exact)); Before?.Invoke(exact, Now); }
            switch (p[0])
            {
                case 0x25: Now.Volume = p[1]; break;
                case 0x27: Now.Gain = p[1]; break;
                case 0x2E: Now.Slot = p[1]; break;
                case 0x33: Now.Eq = p[1..11]; break;
                case 0x37: Now.MicVolume = p[1]; break;
                case 0x39: Now.Sidetone = p[1]; break;
                case 0x49: ChatMix = p[1] != 0; break;
                case 0x8D: Sonar = p[1] != 0; break;
                case 0xB9: Now.Transparency = p[1]; break;
                case 0xBD: Now.Noise = p[1]; break;
                case 0xBF: Now.MicLed = p[1]; break;
                case 0xC1: Now.AutoOff = p[1]; break;
                case 0x43: Now.LineOut = p[1]; break;
                case 0x47: Now.StreamMix = p[1..5]; break;
                case 0x83: Now.DimTimer = p[1]; break;
                case 0x85: Now.Brightness = p[1]; break;
                case 0x89: Now.Home = p[1]; break;
                case 0xB2: Now.Bluetooth = p[1]; break;
                case 0xB3: Now.CallSound = p[1]; break;
                case 0xC3: Now.Wireless = p[1]; break;
                case 0x95: Dark = Drawn = false; break;
                case 0x09: Flash = Now.Copy(); break;
                case 0xB0:
                    reply = Reply(0xB0);
                    bool zero = Environment.TickCount64 < ZeroUntil;
                    (reply[6], reply[7], reply[9]) = ((byte)Battery, (byte)Spare, (byte)(MicMuted ? 1 : 0));
                    if (!zero) (reply[8], reply[10], reply[11], reply[12]) = ((byte)Now.Transparency, (byte)Now.Noise, (byte)Now.MicLed, (byte)Now.AutoOff);
                    reply[14] = (byte)(HeadsetOn ? 8 : 4);
                    reply[15] = (byte)(!HeadsetOn ? 1 : Charging ? 2 : 8);
                    (reply[2], reply[3], reply[13]) = ((byte)Now.Bluetooth, (byte)Now.CallSound, (byte)Now.Wireless);
                    break;
                case 0x20:
                    reply = Reply(0x20);
                    (reply[3], reply[4], reply[6], reply[0x11], reply[0x12]) = ((byte)Now.Volume, (byte)Now.Gain, (byte)Now.Slot, (byte)Now.MicVolume, (byte)Now.Sidetone);
                    Now.Eq.CopyTo(reply, 7);
                    (reply[0x13], reply[0x14], reply[0x15]) = ((byte)Now.LineOut, (byte)MixGame, (byte)MixChat);
                    Now.StreamMix.CopyTo(reply, 0x16);
                    break;
                case 0x80:
                    reply = Reply(0x80);
                    (reply[2], reply[3], reply[5], reply[7]) = ((byte)Now.DimTimer, (byte)Now.Brightness, (byte)Now.Home, (byte)(Sonar ? 1 : 0));
                    break;
                case 0x10: reply = Reply(0x10); "0000.003.082"u8.CopyTo(reply.AsSpan(2)); break;
            }
        }
        if (reply == null)
        {
            if (Echo && p[0] == 0x33) for (byte i = 0; i < 10; i++) Push(0x31, (byte)(i + 1), p[1 + i]);
            else if (Echo && p[0] is not (0x09 or 0x95)) Push(p[..4]);
            return;
        }
        if (Chance(Lost)) return;
        if (Chance(Garble)) switch (Pick(0, 3)) { case 0: Array.Clear(reply, 2, 62); break; case 1: reply[p[0] == 0xB0 ? 6 : 3] = 0x77; break; default: reply = reply[..Pick(2, 12)]; break; }
        int delay = Chance(Late) ? Pick(100, 1500) : Pick(1, 12);
        bool twice = Chance(Double);
        var to = _cmd;
        _ = Task.Delay(delay).ContinueWith(_ => { to?.Deliver(reply); if (twice) to?.Deliver(reply); }, TaskScheduler.Default);
    }

    private static byte[] Reply(byte opcode) { var r = new byte[64]; (r[0], r[1]) = (6, opcode); return r; }

    private sealed class Pipe(ChanceStation owner, HidDeviceInfo info) : IHidChannel
    {
        private readonly System.Threading.Channels.Channel<byte[]> _in = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        private volatile bool _gone;
        public HidDeviceInfo Info => info;
        public void Deliver(byte[] r) => _in.Writer.TryWrite(r);
        public void Close() { _gone = true; _in.Writer.TryComplete(new IOException("The device is not connected.")); }

        private async Task Trouble(CancellationToken ct)
        {
            if (owner.Chance(owner.HangWrite)) { await Task.Delay(1000, ct).ConfigureAwait(false); throw new OperationCanceledException(); }
            if (_gone || owner.Chance(owner.FailWrite)) throw new IOException("The device is not connected.");
        }

        public async Task WriteAsync(byte[] report, CancellationToken ct)
        {
            await Trouble(ct).ConfigureAwait(false);
            var full = new byte[64];
            report.CopyTo(full, 0);
            owner.Handle(full);
        }

        public async Task SetFeatureAsync(byte[] report, CancellationToken ct)
        {
            await Trouble(ct).ConfigureAwait(false);
            if (owner.Chance(owner.FailPicture)) throw new IOException("The device is not connected.");
            if (!StationProtocol.IsAllowedFeature(info, report)) owner.Wrong.Enqueue("picture not allowed: " + Convert.ToHexString(report.AsSpan(0, 8)));
            lock (owner.Lock) { owner.Pictures++; owner.Dark = report[2] != 0 && owner.Drawn; owner.Drawn = true; owner.Note(report[2] == 0 ? "black left" : "black right"); }
        }

        public async Task<byte[]> ReadAsync(CancellationToken ct)
        {
            try { return await _in.Reader.ReadAsync(ct).ConfigureAwait(false); }
            catch (System.Threading.Channels.ChannelClosedException e) { throw new IOException(e.Message); }
        }

        public void Dispose() { _gone = true; _in.Writer.TryComplete(); }
    }
}

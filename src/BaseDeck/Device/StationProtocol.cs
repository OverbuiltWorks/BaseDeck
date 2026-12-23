using BaseDeck.Eq;
using BaseDeck.Hid;

namespace BaseDeck.Device;

/// <summary>What the base station keeps for itself. The number is the command that sets it; <see cref="StationProtocol.IsAllowed"/> has the values.</summary>
public enum StationSetting : byte
{
    /// <summary>1 speakers, 2 stream mix.</summary>
    LineOut = 0x43,
    /// <summary>A step, not minutes: 0 never, then 1, 5, 10, 15, 30, 60 minutes. It only dims.</summary>
    DimTimer = 0x83,
    /// <summary>1 to 10. There is no 0: the base station makes it 1.</summary>
    Brightness = 0x85,
    /// <summary>0 detailed, 1 simple.</summary>
    HomeScreen = 0x89,
    BluetoothAtPowerUp = 0xB2,
    /// <summary>What a phone call does to the game sound: 0 nothing, 1 quieter (12 dB), 2 mute.</summary>
    CallSound = 0xB3,
    /// <summary>0 speed, 1 range.</summary>
    WirelessMode = 0xC3,
}

/// <summary>What the line out plays when it is set to the stream mix, 0 to 100 each. The second byte has no known use and is sent back as it was read.</summary>
public sealed record StreamMix(int Main, int Unused, int Aux, int Mic);

/// <summary>
/// Everything BaseDeck may say to the base station. Each report is checked here just before it is
/// written, so a bug elsewhere can't send an unknown opcode or an out-of-range value.
/// Firmware, bootloader and pairing opcodes are deliberately absent.
/// </summary>
internal static class StationProtocol
{
    public const byte Report = 0x06, EventReport = 0x07;

    // Queries: the reply carries the same opcode.
    public const byte Status = 0xB0, Station = 0x20, SonarFlag = 0x80, FirmwareVersion = 0x10;

    // Commands.
    public const byte Save = 0x09, Volume = 0x25, Gain = 0x27, EqSlot = 0x2E, EqBands = 0x33, MicVolume = 0x37,
        Sidetone = 0x39, ChatMix = 0x49, Sonar = 0x8D, Transparency = 0xB9, Noise = 0xBD, MicLed = 0xBF, AutoOff = 0xC1;

    /// <summary>The stream mix's four values, and "show your own screen again" after a picture.</summary>
    public const byte Mix = 0x47, ScreenBack = 0x95;

    /// <summary>The only thing that is ever sent as a feature report: a picture for the screen.</summary>
    public const byte Picture = 0x93;
    /// <summary>Event: the dial moved the game/chat mix. Two values follow, game and chat, each 0 to 100.</summary>
    public const byte ChatMixMoved = 0x45;

    /// <summary>EQ slots: 0-3 built-in sound modes, 4 the custom curve, 5-18 the base station's own game presets.</summary>
    public const int CustomSlot = 4, LastSlot = 18;

    public static bool IsAllowed(ReadOnlySpan<byte> p) => p switch
    {
        [Status or Station or SonarFlag or FirmwareVersion or Save] => true,
        [Volume, <= NovaProDevice.VolumeSteps] => true,
        [Gain, 1 or 2] => true,
        [EqSlot, <= LastSlot] => true,
        [EqBands, .. var gains] => gains.Length == HardwareEq.BandCount && gains.IndexOfAnyExceptInRange((byte)0, (byte)40) < 0,
        [MicVolume or MicLed or Transparency, >= 1 and <= 10] => true,
        [Sidetone, <= 3] => true,
        [Noise, <= 2] => true,
        [AutoOff, <= 6] => true,
        [ChatMix or Sonar, <= 1] => true,
        [(byte)StationSetting.LineOut, 1 or 2] => true,
        [(byte)StationSetting.DimTimer, <= 6] => true,
        [(byte)StationSetting.Brightness, >= 1 and <= 10] => true,
        [(byte)StationSetting.HomeScreen or (byte)StationSetting.BluetoothAtPowerUp or (byte)StationSetting.WirelessMode, <= 1] => true,
        [(byte)StationSetting.CallSound, <= 2] => true,
        [Mix, <= 100, <= 100, <= 100, <= 100] => true,
        [ScreenBack] => true,
        _ => false,
    };

    public static bool IsQuery(byte opcode) => opcode is Status or Station or SonarFlag or FirmwareVersion;

    // ---- The base station's own settings ----------------------------------------------------

    /// <summary>Which reply holds a setting, and where in it.</summary>
    private static (byte Query, int At) PlaceOf(StationSetting s) => s switch
    {
        StationSetting.LineOut => (Station, 0x13),
        StationSetting.DimTimer => (SonarFlag, 0x02),
        StationSetting.Brightness => (SonarFlag, 0x03),
        StationSetting.HomeScreen => (SonarFlag, 0x05),
        StationSetting.BluetoothAtPowerUp => (Status, 0x02),
        StationSetting.CallSound => (Status, 0x03),
        StationSetting.WirelessMode => (Status, 0x0D),
        _ => throw new ArgumentOutOfRangeException(nameof(s)),
    };

    /// <summary>These are about the headset's radio: like its other settings, only known and changeable while it is on.</summary>
    public static bool NeedsHeadset(StationSetting s) => PlaceOf(s).Query == Status;

    /// <summary>The value in this reply, or null if it isn't in it or isn't one that could be sent: then it is neither shown nor changed.</summary>
    public static int? Read(StationSetting s, byte[] reply)
    {
        var (query, at) = PlaceOf(s);
        return reply.Length > at && reply[1] == query && IsAllowed([(byte)s, reply[at]]) ? reply[at] : null;
    }

    public static StreamMix? ReadMix(byte[] station) =>
        station.Length > 0x19 && station[1] == Station && IsAllowed([Mix, .. station.AsSpan(0x16, 4)]) ? new(station[0x16], station[0x17], station[0x18], station[0x19]) : null;

    // ---- The screen, 128 x 64 ----------------------------------------------------------------

    private const int Tile = 64, PixelsAt = 6, PictureLength = PixelsAt + Tile * Tile / 8;

    /// <summary>
    /// Can this collection take a picture? The base station's firmware loader has another product id but takes reports of
    /// the same kind and size, so this is asked about the very handle that is written to, every time.
    /// </summary>
    public static bool HasScreen(HidDeviceInfo d) =>
        d is { VendorId: NovaProDevice.VendorId, ProductId: 0x12E0 or 0x12E5 or 0x225D, UsagePage: 0xFFC0, FeatureLength: >= PictureLength and <= 1024 };

    /// <summary>The two feature reports that make the screen black, left half first. Black pixels don't glow and don't wear.</summary>
    public static byte[][] BlackScreen(int featureLength)
    {
        byte[] Half(byte x)
        {
            var r = new byte[featureLength];
            ((byte[])[Report, Picture, x, 0, Tile, Tile]).CopyTo(r, 0);
            return r;
        }
        return [Half(0), Half(Tile)];
    }

    /// <summary>One half of a black picture, exactly as in <see cref="BlackScreen"/>: no other feature report may go out.</summary>
    public static bool IsAllowedFeature(HidDeviceInfo to, ReadOnlySpan<byte> r) =>
        HasScreen(to) && r.Length == to.FeatureLength && r[..PixelsAt] is [Report, Picture, 0 or Tile, 0, Tile, Tile] && !r[PixelsAt..].ContainsAnyExcept((byte)0);

    /// <summary>Where a pixel of a 64 x 64 half is in its report: column by column, eight bytes each, the lowest bit on top.</summary>
    public static (int Byte, int Bit) PixelAt(int x, int y) => (PixelsAt + (x * Tile + y) / 8, (x * Tile + y) % 8);

    /// <summary>
    /// Do these replies have the layout this app was written for? Another firmware or model could move the fields;
    /// writing on the strength of misread values would be guesswork. Null when all is well, otherwise what's odd.
    /// </summary>
    public static string? OddLayout(byte[]? status, byte[]? station)
    {
        if (status is { Length: > 0x0F } w)
        {
            if (w[0x06] > 8 || w[0x07] > 8) return $"battery level {Math.Max(w[0x06], w[0x07])} of 8";
            if (w[0x08] > 10) return $"transparency level {w[0x08]}";
            if (w[0x0B] > 10) return $"light level {w[0x0B]}";
            if (w[0x0C] > 6) return $"auto-off setting {w[0x0C]}";
        }
        else if (status != null) return "a short status reply";
        if (station is { Length: > 0x12 } a)
        {
            // Volume 0 is the loudest, so an empty reply must not pass for a setting.
            if (!a.AsSpan(0x03, 0x10).ContainsAnyExcept((byte)0)) return "an empty settings reply";
            if (a[0x03] > NovaProDevice.VolumeSteps) return $"volume {a[0x03]} of {NovaProDevice.VolumeSteps}";
            if (a[0x04] > 2) return $"gain setting {a[0x04]}";
            if (a.AsSpan(0x07, HardwareEq.BandCount).IndexOfAnyExceptInRange((byte)0, (byte)40) >= 0) return "EQ values out of range";
            if (a[0x11] > 10) return $"mic volume {a[0x11]}";
            if (a[0x12] > 3) return $"sidetone {a[0x12]}";
        }
        else if (station != null) return "a short settings reply";
        return null;
    }
}

/// <summary>
/// When to write settings to the base station's flash, which wears with every write: once things have been quiet
/// for a moment, and never more often than every <see cref="MinGap"/>.
/// </summary>
internal sealed class SaveSchedule
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2.5), MinGap = TimeSpan.FromSeconds(30);
    private DateTime _lastChange, _lastSave = DateTime.MinValue;

    public bool Pending { get; private set; }

    public void Changed(DateTime now) { Pending = true; _lastChange = now; }

    /// <summary>How long until the save is due; null when there's nothing to save.</summary>
    public TimeSpan? DueIn(DateTime now)
    {
        if (!Pending) return null;
        var due = _lastChange + Quiet;
        if (_lastSave != DateTime.MinValue && _lastSave + MinGap > due) due = _lastSave + MinGap;
        return due > now ? due - now : TimeSpan.Zero;
    }

    public void Saved(DateTime now) { Pending = false; _lastSave = now; }
    public void Forget() => Pending = false;
}

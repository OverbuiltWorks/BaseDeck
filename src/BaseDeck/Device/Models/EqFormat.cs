using System.Buffers.Binary;
using System.Text;
using BaseDeck.Eq;

namespace BaseDeck.Device.Models;

/// <summary>
/// A parametric band as these headsets store it: frequency (2 bytes), filter type, gain, Q in thousandths (2 bytes).
/// The gain byte is what differs: on some 0 is flat, on others 0 is -10 dB and 20 is flat.
/// </summary>
/// <param name="HalfDbUpFromMinus10">Gain counts half decibels up from -10 dB; otherwise it is a signed number of tenths.</param>
internal sealed record EqFormat(bool HalfDbUpFromMinus10, int FirstType, int LastType)
{
    public const int BandLength = 6, Bands = 10;
    private const ushort Unused = 20001; // the frequency of a band that is switched off

    private static readonly FilterType[] Types = [FilterType.Peaking, FilterType.Peaking, FilterType.LowPass, FilterType.HighPass, FilterType.LowShelf, FilterType.HighShelf, FilterType.Notch];

    private double MaxGain => HalfDbUpFromMinus10 ? 10 : 12;

    public byte[] Encode(ParametricBand b)
    {
        // One that is switched off has no frequency, and the rest of it is only there to be put back: what can't be stored doesn't matter.
        if (!b.Enabled) b = b with { Frequency = 1000, Gain = Math.Abs(b.Gain) <= MaxGain ? b.Gain : 0, Q = b.Q is >= 0.2 and <= 10 ? b.Q : 1, Type = Array.IndexOf(Types, b.Type) is >= 0 and var t && t <= LastType ? b.Type : FilterType.Peaking };
        int type = b.Type switch { FilterType.Peaking => 1, FilterType.LowPass => 2, FilterType.HighPass => 3, FilterType.LowShelf => 4, FilterType.HighShelf => 5, FilterType.Notch => 6, _ => 0 };
        if (type == 0 || type > LastType || !(b.Frequency is >= 20 and <= 20000) || !(Math.Abs(b.Gain) <= MaxGain) || !(b.Q is >= 0.2 and <= 10))
            throw new ArgumentOutOfRangeException(nameof(b), b.ToString());
        var d = new byte[BandLength];
        BinaryPrimitives.WriteUInt16LittleEndian(d, b.Enabled ? (ushort)Math.Round(b.Frequency) : Unused);
        d[2] = (byte)type;
        d[3] = HalfDbUpFromMinus10 ? (byte)Math.Round(2 * (10 + b.Gain)) : (byte)(sbyte)Math.Round(b.Gain * 10);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(4), (ushort)Math.Round(b.Q * 1000));
        return d;
    }

    public byte[] Encode(IReadOnlyList<ParametricBand> bands) =>
        bands.Count == Bands ? bands.SelectMany(Encode).ToArray() : throw new ArgumentException("Ten bands expected.", nameof(bands));

    /// <summary>Ten bands, or null if any of them is out of range: then these bytes are something else.</summary>
    public ParametricBand[]? Decode(ReadOnlySpan<byte> d)
    {
        if (d.Length < Bands * BandLength) return null;
        var bands = new ParametricBand[Bands];
        for (int i = 0; i < Bands; i++)
        {
            var b = d.Slice(i * BandLength, BandLength);
            int f = BinaryPrimitives.ReadUInt16LittleEndian(b), q = BinaryPrimitives.ReadUInt16LittleEndian(b[4..]);
            double gain = HalfDbUpFromMinus10 ? b[3] / 2.0 - 10 : (sbyte)b[3] / 10.0;
            if (f is < 20 or > Unused || q is < 200 or > 10000 || b[2] < FirstType || b[2] > LastType || Math.Abs(gain) > MaxGain) return null;
            bands[i] = new ParametricBand(Types[b[2]], f, gain, q / 1000.0, Enabled: f != Unused && b[2] != 0);
        }
        return bands;
    }

    /// <summary>A name in the plain letters the headsets know, zero-filled.</summary>
    public static byte[] Name(string name, int length)
    {
        var d = new byte[length];
        Encoding.ASCII.GetBytes(new string(name.Take(length - 1).Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray())).CopyTo(d, 0);
        return d;
    }

    /// <summary>Text up to the first zero; null if it isn't text.</summary>
    public static string? Text(ReadOnlySpan<byte> d)
    {
        int end = d.IndexOf((byte)0);
        var s = Encoding.UTF8.GetString(end < 0 ? d : d[..end]).Trim();
        return s.Length == 0 || s.Any(c => char.IsControl(c) || c == '\uFFFD') ? null : s;
    }
}

using System.Globalization;
using BaseDeck.Hid;

namespace BaseDeck.Device.Models;

/// <summary>Why a SteelSeries product id is left alone.</summary>
internal enum HandsOff
{
    /// <summary>The device is being updated.</summary>
    Bootloader,
    /// <summary>The headset itself on its charging cable, not its base station or dongle.</summary>
    Cable,
    /// <summary>A base station plugged in, or switched, so that it doesn't take commands: move the cable.</summary>
    WrongPortElite,
    /// <summary>The same for the Omni, which has a switch.</summary>
    WrongPortOmni,
    /// <summary>Sources disagree on what it is.</summary>
    Unsure,
}

/// <summary>Product ids that are never opened, whatever else is asked for. The one list of them.</summary>
internal static class HeadsetIds
{
    public static readonly IReadOnlyDictionary<ushort, HandsOff> LeftAlone = new (HandsOff Why, ushort[] Ids)[]
    {
        (HandsOff.Bootloader, [
            0x12CC, 0x12CF, 0x12FB,                                 // Nova Pro wired
            0x12E1, 0x12E7, 0x225F, 0x12E3, 0x12E9, 0x2241, 0x2243, 0x2261, // Nova Pro Wireless: base, headset
            0x2245, 0x2271, 0x2273, 0x2291, 0x2297,                 // Nova Elite, Nova Pro Omni
            0x2203, 0x2207, 0x220B, 0x223B, 0x227B, 0x2259, 0x227F, 0x229F, 0x2299, // Nova 7
            0x2233, 0x2254, 0x2265, 0x2231,                         // Nova 5
            0x226A, 0x226E, 0x2268, 0x12ED]),                       // Nova 3
        (HandsOff.Cable, [
            0x12E2, 0x12E8, 0x2240, 0x2242, 0x2260, 0x2249, 0x2296, // Nova Pro Wireless, Elite, Omni
            0x2200, 0x2204, 0x2208, 0x2238, 0x2256, 0x2278, 0x227C, 0x2288, 0x229C, // Nova 7
            0x2230, 0x2267]),                                       // Nova 5, Nova 3P
        (HandsOff.WrongPortElite, [0x2246, 0x2247, 0x2272]),
        (HandsOff.WrongPortOmni, [0x2292, 0x2293]),
        (HandsOff.Unsure, [0x22A4, 0x228A, 0x2255]),
    }.SelectMany(g => g.Ids.Select(id => (id, g.Why))).ToDictionary(x => x.id, x => x.Why);

    /// <summary>Product id from a path like \\?\hid#vid_1038&amp;pid_12e0&amp;mi_04…, so that nothing has to be opened to know it.</summary>
    public static ushort? FromPath(string path)
    {
        int i = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        return i >= 0 && i + 8 <= path.Length && ushort.TryParse(path.AsSpan(i + 4, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>May this collection be opened at all? Not if it is on the list, nor if its name doesn't say what it is.</summary>
    public static bool MayTouch(string path) => FromPath(path) is ushort id && !LeftAlone.ContainsKey(id);

    /// <summary>Everything of this vendor that may be looked at, or only some product ids. The choice is made before anything is opened.</summary>
    public static List<HidDeviceInfo> Enumerate(IHidBus bus, ushort vendorId, ushort[]? only = null) =>
        bus.Paths(vendorId).Where(p => MayTouch(p) && only?.Contains(FromPath(p)!.Value) != false).Select(bus.Query).OfType<HidDeviceInfo>().ToList();

    /// <summary>What to tell someone whose only SteelSeries device is one of these; null for nothing useful.</summary>
    public static (string Status, string Advice)? Advice(HandsOff why) => why switch
    {
        HandsOff.Bootloader => ("Headset is being updated", "A SteelSeries device is in firmware update mode. Let the update finish; BaseDeck won't touch it until then. " +
            "If no update is running, unplug the device and plug it back in."),
        HandsOff.Cable => ("Only the charging cable", "The headset is connected via its charging cable only, so BaseDeck can't read it. Plug its base station or USB dongle into this PC instead."),
        HandsOff.WrongPortElite => ("Wrong USB port", "The base station is plugged into a port without PC controls. Move the USB cable to PC port 1 on the base station."),
        HandsOff.WrongPortOmni => ("Base station is switched away", "The base station isn't switched to the PC control port. Set the switch on the base station to USB-1."),
        _ => null,
    };
}

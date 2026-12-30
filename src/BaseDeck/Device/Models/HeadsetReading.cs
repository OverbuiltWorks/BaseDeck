using System.Collections.Immutable;
using BaseDeck.Eq;

namespace BaseDeck.Device.Models;

internal enum HeadsetLink { Off, On, NotPaired }
internal enum HeadsetPower { OnBattery, Charging, PluggedIn }

/// <summary>What a headset has told so far. Null means not known, and is shown that way or not at all, never guessed.</summary>
internal sealed record HeadsetReading
{
    public HeadsetLink? Link { get; set; }
    /// <summary>Percent. Only while the headset is on: the number that comes from one that is off is an old one.</summary>
    public int? Battery { get; set; }
    public HeadsetPower? Power { get; set; }
    /// <summary>The battery in the base station's slot, percent.</summary>
    public int? Spare { get; set; }
    public bool? MicMuted { get; set; }
    /// <summary>Levels of the game/chat dial, 0 to 100 each.</summary>
    public (int Game, int Chat)? Mix { get; set; }
    public string? EqName { get; set; }
    /// <summary>The owner typed that name.</summary>
    public bool EqNameIsOwn { get; set; }
    public IReadOnlyList<ParametricBand>? Eq { get; set; }
    /// <summary>What a base station keeps in its Custom slot, also while it plays another preset. Null for headsets without slots.</summary>
    public IReadOnlyList<ParametricBand>? CustomSlot { get; set; }
    /// <summary>The curve that writing an EQ replaces.</summary>
    public IReadOnlyList<ParametricBand>? OwnEq => CustomSlot ?? Eq;
    public string? Firmware { get; set; }
    /// <summary>Single settings by the opcode they belong to; <see cref="HeadsetFamily.Settings"/> says what they mean.</summary>
    public ImmutableDictionary<byte, int> Values { get; set; } = ImmutableDictionary<byte, int>.Empty;

    /// <summary>The headset is off or away: nothing about its battery or microphone is known.</summary>
    public void Gone(HeadsetLink link)
    {
        Link = link;
        Battery = null; Power = null; MicMuted = null; Mix = null;
    }
}

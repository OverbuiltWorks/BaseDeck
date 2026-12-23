using BaseDeck.Eq;

namespace BaseDeck.Device.Models;

/// <summary>What an event asks for: just showing what it said, or a question about the rest.</summary>
internal enum After { Nothing, Show, AskStatus, AskAll }

/// <summary>Reads a reply or event into <paramref name="r"/>. <paramref name="d"/> starts at the opcode. Returns what is odd about it, or null.</summary>
internal delegate string? Decoder(HeadsetModel m, ReadOnlySpan<byte> d, HeadsetReading r);
internal delegate After EventDecoder(HeadsetModel m, ReadOnlySpan<byte> d, HeadsetReading r);

/// <summary>
/// A question BaseDeck may ask. <paramref name="Payload"/> is opcode and arguments; the rest of the report is zeros.
/// </summary>
/// <param name="MinLength">Bytes the reply must have, counted from the opcode.</param>
/// <param name="HeadsetOn">Only worth asking while the headset is on.</param>
/// <param name="Once">Doesn't change while it is plugged in.</param>
/// <param name="Feature">The reply is too long for an input report and is fetched as a feature report.</param>
/// <param name="NameFrom">Where in the reply a name starts that may be the owner's own: that doesn't go into a test report.</param>
internal sealed record Query(byte[] Payload, string What, int MinLength, Decoder Decode, bool HeadsetOn = false, bool Once = false, bool Feature = false, int NameFrom = 0)
{
    public byte Opcode => Payload[0];
    /// <summary>Is this the reply? Some replies repeat which EQ they are about.</summary>
    public bool Answers(ReadOnlySpan<byte> d) => d.Length > 0 && d[0] == Opcode && (Payload.Length < 2 || (d.Length > 1 && d[1] == Payload[1]));
}

/// <summary>A command that changes something, with the values each argument may have. See <see cref="HeadsetFamily.OwnerHasTested"/>.</summary>
/// <param name="Rule">A condition between the arguments, if there is one.</param>
internal sealed record WriteCommand(string Name, byte Opcode, params int[][] Args)
{
    public Func<IReadOnlyList<int>, bool>? Rule { get; init; }

    public byte[] Encode(params int[] values)
    {
        if (!Fits(values)) throw new ArgumentOutOfRangeException(nameof(values), $"{Name}: {string.Join(", ", values)}");
        return [Opcode, .. values.Select(v => (byte)v)];
    }

    private bool Fits(IReadOnlyList<int> values) =>
        values.Count == Args.Length && !values.Where((v, i) => !Args[i].Contains(v)).Any() && Rule?.Invoke(values) != false;

    public bool Matches(ReadOnlySpan<byte> payload) => payload.Length > 0 && payload[0] == Opcode && Fits(payload[1..].ToArray().Select(b => (int)b).ToArray());
}

/// <summary>A setting that is one number: how it is called, what may be written, what may be read, and how it is said.</summary>
/// <param name="Writable">The values its command takes; empty when there is no such command.</param>
/// <param name="Text">Null: it is only there for its command and is never shown.</param>
/// <param name="ReadUpTo">Values from 0 to this can be read, also when only some of them can be written.</param>
internal sealed record Setting(byte Opcode, string Label, int[] Writable, Func<int, string>? Text = null, int? ReadUpTo = null)
{
    public bool CanBe(int v) => ReadUpTo is int max ? v >= 0 && v <= max : Writable.Contains(v);
}

/// <summary>One step of writing an EQ, and how long the headset needs after it.</summary>
internal sealed record EqMessage(byte[] Payload, int ThenWaitMs = 0, bool Feature = false);

/// <summary>Headsets that speak the same way: where they listen, what may be asked, what the replies mean.</summary>
internal sealed record HeadsetFamily
{
    public required string Name { get; init; }
    /// <summary>What is plugged into the PC, for messages.</summary>
    public required string Plug { get; init; }
    /// <summary>The USB interfaces for questions and for events, as in Windows' device paths.</summary>
    public required string Interface { get; init; }
    public string? EventInterface { get; init; }
    /// <summary>Report ids; 0 for devices that don't number their reports.</summary>
    public byte Report { get; init; }
    public byte EventReport { get; init; }
    /// <summary>Report length on Windows, with the id.</summary>
    public int Length { get; init; } = 65;

    /// <summary>All that may be sent. The first one is the status, which is also what is polled. Empty: nothing is ever sent.</summary>
    public Query[] Queries { get; init; } = [];
    public EventDecoder? Event { get; init; }
    /// <summary>How often to ask for the status when nothing was heard for that long. Null: never, only at the start and when the headset comes back.</summary>
    public TimeSpan? Poll { get; init; }
    /// <summary>Has a battery and a radio link that can be off.</summary>
    public bool Wireless { get; init; } = true;
    /// <summary>The battery is reported in quarters.</summary>
    public bool Quarters { get; init; }
    /// <summary>It is known what its battery number means.</summary>
    public bool BatteryScaleKnown { get; init; } = true;
    public bool TellsBattery => Wireless && BatteryScaleKnown;
    /// <summary>It has parts that are only read when it connects: neither its events nor its status tell when they change.</summary>
    public bool ReadsOnce => Queries.Skip(1).Any(q => !q.Once);

    public Setting[] Settings { get; init; } = [];
    /// <summary>
    /// The commands that change something, from the notes of other projects, for the day an owner has tried them.
    /// Until <see cref="OwnerHasTested"/> is set in the code, <see cref="ReadOnlyHeadset"/> refuses every one of them.
    /// </summary>
    public WriteCommand[] Commands { get; init; } = [];
    /// <summary>Name and ten bands to the messages that would put them on the headset.</summary>
    public Func<string, IReadOnlyList<ParametricBand>, EqMessage[]>? EncodeEq { get; init; }
    public required bool OwnerHasTested { get; init; }

    public bool MayAsk(ReadOnlySpan<byte> payload)
    {
        foreach (var q in Queries) if (payload.SequenceEqual(q.Payload)) return true;
        return false;
    }

    public IEnumerable<WriteCommand> AllCommands => Settings.Where(s => s.Writable.Length > 0).Select(s => new WriteCommand(s.Label, s.Opcode, s.Writable)).Concat(Commands);

    public bool IsWrite(ReadOnlySpan<byte> payload)
    {
        foreach (var c in AllCommands) if (c.Matches(payload)) return true;
        return false;
    }

    /// <summary>Note a setting, if the value is one it can have.</summary>
    public bool Put(HeadsetReading r, byte opcode, int value)
    {
        if (Settings.FirstOrDefault(s => s.Opcode == opcode) is not { } s || !s.CanBe(value)) return false;
        r.Values = r.Values.SetItem(opcode, value);
        return true;
    }
}

/// <summary>One product id.</summary>
/// <param name="HasMix">It has a game/chat dial. Others report a fixed value.</param>
/// <param name="HasSidetone">The sidetone setting does something on it.</param>
internal sealed record HeadsetModel(ushort Id, string Name, HeadsetFamily Family, bool HasMix = true, bool HasSidetone = true)
{
    /// <summary>What the headset told, as label and plain text, without its battery and link.</summary>
    public IEnumerable<(string Label, string Text)> Rows(HeadsetReading r)
    {
        if (r.MicMuted is bool muted) yield return ("Microphone", muted ? "Muted" : "On");
        if (r.Mix is { } mix) yield return ("Game/chat dial", mix.Game == mix.Chat ? "In the middle" : $"Game {mix.Game}%, chat {mix.Chat}%");
        foreach (var s in Family.Settings)
            if (s.Text != null && r.Values.TryGetValue(s.Opcode, out int v) && (HasSidetone || s.Label != "Sidetone")) yield return (s.Label, s.Text(v));
        if (r.EqName != null) yield return ("EQ", r.EqName);
    }

    /// <summary>"71%", "about 75%", "unknown"; with the charging state if there is one.</summary>
    public string BatteryText(HeadsetReading r, bool withPower = true)
    {
        string level = r.Battery switch { null => "unknown", 0 when Family.Quarters => "nearly empty", int b when Family.Quarters => $"about {b}%", int b => $"{b}%" };
        return !withPower ? level : r.Power switch { HeadsetPower.Charging => level + ", charging", HeadsetPower.PluggedIn => level + ", plugged in", _ => level };
    }
}

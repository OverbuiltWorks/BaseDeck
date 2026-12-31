using BaseDeck.Audio;
using BaseDeck.Eq;

namespace BaseDeck.Device.Models;

/// <summary>
/// The headsets that are only read until their owner allows more. The byte layouts are facts collected from HeadsetControl, Linux-Arctis-Manager, Arctis Sound
/// Manager, the Linux kernel, Hushdeck, arctis-omni-linux, headroom, NovaConnect and others, checked against captures where there are
/// any; no code was taken. In the decoders, byte 0 is the opcode, so the numbers are one lower than in notes that count the report id.
/// </summary>
internal static class HeadsetModels
{
    // Set one of these to true only after an owner of such a headset has tried its commands. Until then an owner can allow them for
    // the own headset, under Settings: see ReadOnlyHeadset.AllowWritesAsync.
    private const bool OwnerHasTestedNovaProWired = false;
    private const bool OwnerHasTestedNovaElite = false;
    private const bool OwnerHasTestedNovaProOmni = false;
    private const bool OwnerHasTestedNova7Gen1 = false;
    private const bool OwnerHasTestedNova7Gen2 = false;
    private const bool OwnerHasTestedNova7XWhite = false;
    private const bool OwnerHasTestedNova5 = false;
    private const bool OwnerHasTestedNova3Wireless = false;
    private const bool OwnerHasTestedNova3 = false;

    // ---- Values and how they are said ---------------------------------------------------------

    private static int[] Range(int from, int to) => Enumerable.Range(from, to - from + 1).ToArray();
    private static readonly int[] Switch = [0, 1], Percent = Range(0, 100), Minutes = [0, 1, 5, 10, 15, 30, 45, 60, 75, 90], TimerMinutes = [0, 1, 5, 10, 15, 30, 60];
    private static string OnOff(int v) => v == 0 ? "Off" : "On";
    private static string LowToHigh(int v) => new[] { "Off", "Low", "Medium", "High" }[v];
    private static Func<int, string> Of(int max) => v => $"{v} of {max}";
    private static Func<int, string> OffOr(int max) => v => v == 0 ? "Off" : $"{v} of {max}";
    private static string AfterMinutes(int minutes) => minutes switch { 0 => "Never", 1 => "After 1 minute", _ => $"After {minutes} minutes" };
    private static string Call(int v) => new[] { "Game sound stays", "Game sound gets quieter", "Game sound is muted" }[v];

    private static readonly EqFormat HalfDb = new(true, 1, 5), Tenths = new(false, 1, 6), TenthsOrNone = new(false, 0, 6), TenthsElite = new(false, 1, 5);
    private static WriteCommand[] Many(string name, byte opcode, int bands, int from, int to) => [new(name, opcode, Enumerable.Repeat(Range(from, to), bands).ToArray())];

    // ---- Nova Pro wired (GameDAC Gen 2) -------------------------------------------------------
    // Its opcodes are a smaller set than the wireless base's. Asking it 06 B0, which is the wireless status query, was reported
    // to make the volume jump to maximum, so it must never be in this list; nor may any other opcode the wired model doesn't define.

    private static readonly string[] BasePresets = ["Flat", "Bass Boost", "Focus", "Smiley", "Custom", "Apex", "Baldur's Gate 3", "COD MWII", "COD Warzone 2", "Destiny 2", "Diablo IV",
        "Fortnite", "FPS Footsteps", "GTA V", "Minecraft", "Overwatch 2", "PUBG", "Rainbow Six Siege", "Rocket League"];

    private static readonly HeadsetFamily NovaProWired = new()
    {
        Name = "Nova Pro wired", Plug = "base station", Interface = "mi_04", EventInterface = "mi_04", Report = 0x06, EventReport = 0x07, Length = 64,
        Wireless = false, Poll = TimeSpan.FromSeconds(60), OwnerHasTested = OwnerHasTestedNovaProWired,
        Queries =
        [
            new([0x20], "settings", 25, (m, d, r) =>
            {
                if (d[1] > 3) return $"sound input {d[1]}";
                if (d[2] > NovaProDevice.VolumeSteps) return $"volume {d[2]} of {NovaProDevice.VolumeSteps}";
                if (d[3] is not (1 or 2)) return $"gain setting {d[3]}";
                if (d[4] > 1) return $"surround setting {d[4]}";
                if (d[5] >= BasePresets.Length) return $"EQ number {d[5]}";
                if (d.Slice(6, 10).IndexOfAnyExceptInRange((byte)0, (byte)40) >= 0) return "EQ values out of range";
                if (d[16] is < 1 or > 10) return $"microphone volume {d[16]}";
                if (d[17] > 3) return $"sidetone {d[17]}";
                if (d[18] is not (1 or 2)) return $"line-out setting {d[18]}";
                if (d.Slice(19, 3).IndexOfAnyExceptInRange((byte)0, (byte)100) >= 0 || d[23] > 100 || d[24] > 100) return "mix levels out of range";
                var f = m.Family;
                r.Link = HeadsetLink.On;
                f.Put(r, 0x25, d[2]); f.Put(r, 0x27, d[3]); f.Put(r, 0x37, d[16]); f.Put(r, 0x39, d[17]); f.Put(r, 0x43, d[18]); f.Put(r, 0x2E, d[5]);
                r.Mix = (d[19], d[20]);
                ShowBasePreset(r, d[5], HardwareEq.AsBands(d.Slice(6, 10).ToArray().Select(HardwareEq.Decode).ToArray()));
                return null;
            }),
            new([0x80], "screen", 4, (m, d, r) => d[1] > 6 || !m.Family.Put(r, 0x85, d[2]) ? "screen values out of range" : null, Once: true),
            new([0x10], "firmware", 37, (_, d, r) => Firmware(d, 3, r), Once: true),
        ],
        Event = (m, d, r) => d[0] switch
        {
            0x45 when d[1] <= 100 && d[2] <= 100 => Mix(r, d[1], d[2]),
            0x2E or 0x31 => After.AskStatus,
            0x25 or 0x27 or 0x37 or 0x39 or 0x43 or 0x85 when m.Family.Put(r, d[0], d[1]) => After.Show,
            _ => After.Nothing,
        },
        Settings =
        [
            new(0x25, "Volume", [], v => $"{VolumeBridge.RawToPercent(v)}%", NovaProDevice.VolumeSteps), // read only: writing 0 would be the loudest there is
            new(0x27, "Output gain", [1, 2], v => v == 2 ? "High" : "Low"),
            new(0x37, "Microphone volume", Range(1, 10), Of(10)),
            new(0x39, "Sidetone", Range(0, 3), LowToHigh),
            new(0x43, "Line out", [1, 2], v => v == 1 ? "Speakers" : "Streaming"),
            new(0x85, "Screen brightness", Range(1, 10), Of(10)),
            new(0x83, "Screen timer", Range(0, 6)), new(0x2E, "EQ preset", Range(0, 18)), new(0x49, "Software game/chat mix", Switch), new(0x8D, "Mixer present", Switch),
        ],
        Commands = [.. Many("Custom EQ", 0x33, 10, 0, 40), new("Stream mix", 0x47, Percent, [0], Percent, Percent), new("Give the screen back", 0x95), new("Save", 0x09)],
    };

    private static void ShowBasePreset(HeadsetReading r, int number, IReadOnlyList<ParametricBand>? custom)
    {
        r.CustomSlot = custom;
        r.EqName = number < BasePresets.Length ? BasePresets[number] : "Another preset";
        // The base tells only the curve of the Custom slot. Flat is known; the shape of the others isn't.
        r.Eq = number == 4 ? custom : number == 0 ? HardwareEq.AsBands(new double[HardwareEq.BandCount]) : null;
    }

    private static After Mix(HeadsetReading r, int game, int chat) { r.Mix = (game, chat); return After.Show; }

    /// <summary>Version texts of 12 characters each, filled with zeros in front or behind.</summary>
    private static string? Firmware(ReadOnlySpan<byte> d, int fields, HeadsetReading r)
    {
        var parts = new List<string>();
        for (int i = 0; i < fields && 1 + (i + 1) * 12 <= d.Length; i++)
        {
            var s = EqFormat.Text(d.Slice(1 + i * 12, 12).TrimStart((byte)0));
            if (s != null && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) parts.Add(s);
        }
        if (parts.Count == 0) return "no version text";
        r.Firmware = string.Join(" · ", parts.Distinct());
        return null;
    }

    // ---- Nova Elite and Nova Pro Omni ---------------------------------------------------------
    // Opcode 27 is a volume limiter here, not the output gain. 01, 02, B1 and FD reset things or belong to updates: never.

    private static HeadsetFamily EliteFamily(bool elite, bool tested) => new()
    {
        Name = elite ? "Nova Elite" : "Nova Pro Omni", Plug = "base station", Interface = "mi_03", EventInterface = "mi_03", Report = 0x01, EventReport = 0x07, Length = 64,
        Poll = TimeSpan.FromSeconds(60), OwnerHasTested = tested,
        Queries =
        [
            new([0xB0], "status", 16, (m, d, r) =>
            {
                var f = m.Family;
                if (d[13] is not (1 or 2 or 4 or 8)) return $"link state {d[13]}";
                if (d[14] is not (1 or 2 or 4 or 8)) return $"power state {d[14]}";
                if (d[5] > 100 || d[6] > 100) return $"battery {Math.Max(d[5], d[6])}%";
                if (d[7] > 10 || d[9] > 2 || d[10] > 10 || d[11] > 6 || d[15] > 3) return "settings out of range";
                if (d[1] > 1 || d[2] > 2 || d[8] > 1 || d[12] > 1) return "switches out of range";
                r.Spare = d[6] == 0 ? null : d[6];
                f.Put(r, 0xB2, d[1]); f.Put(r, 0xB3, d[2]);
                if (d[13] != 8)
                {
                    var mix = r.Mix; // the base station's, which is still there
                    r.Gone(d[13] == 4 ? HeadsetLink.Off : HeadsetLink.NotPaired);
                    r.Mix = mix;
                    r.Values = r.Values.RemoveRange([0xBD, 0xB9, 0xB8, 0xBF, 0xC1, 0xC3]); // these live in the headset
                    return null;
                }
                r.Link = HeadsetLink.On;
                r.Battery = d[5];
                r.Power = ElitePower(d[14]);
                r.MicMuted = d[8] == 1;
                f.Put(r, 0xBD, d[9]); f.Put(r, 0xB9, d[7]); f.Put(r, 0xB8, d[15]); f.Put(r, 0xBF, d[10]); f.Put(r, 0xC1, d[11]); f.Put(r, 0xC3, d[12]);
                return null;
            }),
            new([0x20], "sound settings", 172, (m, d, r) =>
            {
                var f = m.Family;
                var bands = TenthsElite.Decode(d.Slice(1, 60));
                if (bands == null) return "EQ values out of range";
                if (d[141] > 3 || d[142] > NovaProDevice.VolumeSteps || d[143] > 1 || d[144] > 1) return $"volume {d[142]} of {NovaProDevice.VolumeSteps}, or a switch next to it";
                if (d[145] is < 1 or > 10 || d[146] is < 1 or > 10 || d[147] is not (1 or 2) || d[148] > 5) return "microphone or preset settings out of range";
                if (d[151] > 100 || d[152] > 100 || d[169] > 1) return "mix levels out of range";
                if (elite ? d[164] is not (0x00 or 0x01 or 0x10 or 0x11) || d[165] > 3 || d[166] > 3 || d[170] is < 1 or > 10 || d[171] > 1 : d[164] > 1 || d[165] > 3) return "noise reduction or sidetone out of range";
                f.Put(r, 0x25, d[142]); f.Put(r, 0x27, d[143]); f.Put(r, 0x37, d[145]); f.Put(r, 0x43, d[147]);
                f.Put(r, 0x38, d[169] == 0 ? 0 : d[146]);
                if (elite) f.Put(r, 0x39, d[171] == 0 ? 0 : d[170]);
                f.Put(r, 0x3C, (d[164] & 1) == 0 ? 0 : d[165]);
                r.Mix = (d[151], d[152]);
                ShowBasePreset(r, d[148] == 5 ? 255 : d[148], bands);
                return null;
            }, Feature: true),
            new([0x80], "screen", 11, (m, d, r) => d[1] > 6 || !m.Family.Put(r, 0x85, d[2]) ? "screen values out of range" : null, Once: true),
            new([0x10], "firmware", 61, (_, d, r) => Firmware(d, 5, r), Once: true),
        ],
        Event = (m, d, r) =>
        {
            var f = m.Family;
            bool on = r.Link == HeadsetLink.On;
            switch (d[0])
            {
                case 0xB7 when d[1] <= 100 && d[2] <= 100 && d[3] is 1 or 2 or 4 or 8:
                    r.Spare = d[2] == 0 ? null : d[2];
                    if (r.Link == null || on != (d[3] != 1)) return After.AskStatus; // it doesn't say whether the headset is linked
                    if (on) { r.Battery = d[1]; r.Power = ElitePower(d[3]); }
                    return After.Show;
                case 0xB5: return (d[3] == 8) == on ? After.Nothing : After.AskAll;
                case 0xBB when d[1] <= 1 && on: r.MicMuted = d[1] == 1; return After.Show;
                case 0x45 when d[1] <= 100 && d[2] <= 100: return Mix(r, d[1], d[2]);
                case 0x38 or 0x39 when d[1] <= 1 && d[2] is >= 1 and <= 10: return f.Put(r, d[0], d[1] == 0 ? 0 : d[2]) ? After.Show : After.Nothing;
                case 0x1B: return After.AskAll;
                case 0x25 or 0x27 or 0x37 or 0x43 or 0x85 or 0xB2 or 0xB3 or 0xB8 or 0xB9 or 0xBD or 0xBF or 0xC1 or 0xC3: return f.Put(r, d[0], d[1]) ? After.Show : After.Nothing;
                default: return After.Nothing;
            }
        },
        Settings =
        [
            new(0x25, "Volume", [], v => $"{VolumeBridge.RawToPercent(v)}%", NovaProDevice.VolumeSteps),
            new(0xBD, "Noise control", Range(0, 2), v => new[] { "Off", "Transparency", "Noise canceling" }[v]),
            new(0xB8, "Noise canceling level", Range(1, 3), Of(3)),
            new(0xB9, "Transparency level", Range(1, 10), Of(10)),
            new(0x27, "Volume limiter", Switch, OnOff),
            new(0x37, "Microphone volume", Range(1, 10), Of(10)),
            new(0x38, "Sidetone", [], OffOr(10), 10),
            .. elite ? new Setting[] { new(0x39, "Sidetone without boom", [], OffOr(10), 10) } : [],
            new(0x3C, "Mic noise reduction", [], OffOr(3), 3),
            new(0xBF, "Mute light", Range(0, 10), OffOr(10)),
            new(0xC1, "Turns off when idle", Range(0, 6), v => AfterMinutes(TimerMinutes[v])),
            new(0x43, "Line out", [1, 2], v => v == 1 ? "Speakers" : "Streaming"),
            new(0xC3, "Wireless mode", [], v => v == 0 ? "Speed" : "Range", 1),
            new(0xB2, "Bluetooth at power-on", Switch, OnOff),
            new(0xB3, "In a Bluetooth call", Range(0, 2), Call),
            new(0x85, "Screen brightness", Range(1, 10), Of(10)),
            new(0x83, "Screen saver delay", Range(0, 6)), new(0x88, "Screen saver", Switch), new(0x89, "Home view", Switch), new(0x8A, "Home option", Range(0, 2)),
            new(0x49, "Software game/chat mix", Switch), new(0x8D, "Mixer present", Switch),
        ],
        Commands =
        [
            new("Sidetone", 0x38, Switch, Range(1, 10)),
            .. elite
                ? new WriteCommand[] { new("Sidetone without boom", 0x39, Switch, Range(1, 10)), new("Mic noise reduction", 0x3C, [0x00, 0x01, 0x10, 0x11], Range(1, 3), Range(1, 3)) }
                : [new("Mic noise reduction", 0x3C, Switch, Range(1, 3)), new("Save", 0x09)],
            new("Stream mix", 0x47, Percent, Percent, Percent, Percent) { Rule = v => v[0] == v[1] }, // the main level goes out twice
        ],
        // Only the Custom slot (4): the others ignore the bands.
        EncodeEq = (name, bands) => [new([0x1B, 0x04, .. "CUSTOM"u8, .. EqFormat.Name(name, 61), .. TenthsElite.Encode(bands)], Feature: true)],
        EqParts = [new([0x1B, 0x04, .. "CUSTOM"u8], 61, TenthsElite)],
    };

    private static HeadsetPower? ElitePower(int code) => code switch { 2 => HeadsetPower.Charging, 4 => HeadsetPower.PluggedIn, 8 => HeadsetPower.OnBattery, _ => null };

    private static readonly HeadsetFamily NovaElite = EliteFamily(elite: true, OwnerHasTestedNovaElite), NovaProOmni = EliteFamily(elite: false, OwnerHasTestedNovaProOmni);

    // ---- Dongles: Nova 7, 5 and 3 Wireless ----------------------------------------------------

    /// <summary>The status reply of the dongles. A headset that is off still has its last battery level in it: that is never believed.</summary>
    private static string? DongleStatus(ReadOnlySpan<byte> d, HeadsetReading r, int battery, int most, int mix)
    {
        int power = battery + 1;
        if (d[1] > 3) return $"connection state {d[1]}";
        if (d[power] > 3) return $"charging state {d[power]}";
        if (d[1] != 3) { DongleGone(d[1], r); return null; }
        if (d[battery] > most) return $"battery {d[battery]} of {most}";
        if (mix > 0 && (d[mix] > 100 || d[mix + 1] > 100)) return $"game/chat dial {d[mix]}, {d[mix + 1]}";
        r.Link = HeadsetLink.On;
        r.Battery = most == 4 ? d[battery] * 25 : d[battery];
        r.Power = DonglePower(d[power]);
        r.Mix = mix > 0 ? (d[mix], d[mix + 1]) : null;
        return null;
    }

    /// <summary>With these, the settings live in the headset too.</summary>
    private static void DongleGone(int connection, HeadsetReading r)
    {
        r.Gone(connection == 2 ? HeadsetLink.Off : HeadsetLink.NotPaired);
        r.Values = r.Values.Clear();
        r.Eq = null; r.EqName = null;
    }

    private static HeadsetPower? DonglePower(int code) => code switch { 1 => HeadsetPower.Charging, 2 => HeadsetPower.PluggedIn, 3 => HeadsetPower.OnBattery, _ => null };

    /// <summary>Events the dongles share. The headset coming back is the moment to read everything again.</summary>
    private static After DongleEvent(HeadsetModel m, ReadOnlySpan<byte> d, HeadsetReading r, int most, bool showBattery = true)
    {
        bool on = r.Link == HeadsetLink.On;
        switch (d[0])
        {
            case 0xB9 when d[1] == 3: return on ? After.Nothing : After.AskAll;
            case 0xB9 when d[1] < 3: DongleGone(d[1], r); return After.Show;
            case 0xB7 when on && showBattery && d[1] <= most: r.Battery = most == 4 ? d[1] * 25 : d[1]; return After.Show;
            case 0xBB when on && d[1] <= 3: r.Power = DonglePower(d[1]); return After.Show;
            case 0x45 when on && m.HasMix && d[1] <= 100 && d[2] <= 100: return Mix(r, d[1], d[2]);
            case 0x27 or 0x35 or 0x37 or 0x39 or 0x3A or 0xA3 or 0xAE or 0xB2 or 0xB3 when on: return m.Family.Put(r, d[0], d[1]) ? After.Show : After.Nothing;
            default: return After.Nothing;
        }
    }

    private static readonly WriteCommand SaveCommand = new("Save", 0x09);

    private static readonly Setting[] Nova7Settings =
    [
        new(0x37, "Microphone volume", Range(0, 7), Of(7)),
        new(0x39, "Sidetone", Range(0, 3), LowToHigh),
        new(0x3A, "Volume limiter", Switch, OnOff),
        new(0xAE, "Mute light", Range(0, 3), OffOr(3)),
        new(0xA3, "Turns off when idle", Minutes, AfterMinutes),
        new(0xB2, "Bluetooth at power-on", Switch, OnOff),
        new(0xB3, "In a Bluetooth call", Range(0, 2), Call),
    ];

    // The first generation can't tell its settings, so there is nothing to put back: its owner is told so before writing to it.
    private static readonly HeadsetFamily Nova7Gen1 = new()
    {
        Name = "Nova 7, first generation", Plug = "USB dongle", Interface = "mi_03", EventInterface = "mi_05", Quarters = true, Poll = TimeSpan.FromSeconds(60), OwnerHasTested = OwnerHasTestedNova7Gen1,
        // What follows after byte 5 has no meaning, and isn't always zero.
        Queries = [new([0xB0], "status", 6, (m, d, r) => DongleStatus(d, r, battery: 2, most: 4, mix: m.HasMix ? 4 : 0))],
        Event = (m, d, r) => DongleEvent(m, d, r, most: 4),
        Settings = Nova7Settings,
        Commands = [.. Many("EQ", 0x33, 10, 0, 40), SaveCommand],
    };

    // Two sources read 2258's battery in quarters and five in percent, and nobody has published a reply. 3 could be 75 % or 3 %.
    private static readonly HeadsetFamily Nova7XWhite = Nova7Gen1 with
    {
        Name = "Nova 7X white (battery scale not known)", Quarters = false, BatteryScaleKnown = false, OwnerHasTested = OwnerHasTestedNova7XWhite,
        Queries =
        [
            new([0xB0], "status", 6, (m, d, r) =>
            {
                var odd = DongleStatus(d, r, battery: 2, most: 100, mix: 4);
                r.Battery = null;
                return odd;
            }),
        ],
        Event = (m, d, r) => DongleEvent(m, d, r, most: 0, showBattery: false),
        // The settings and the save are the same in both generations, so they fit whichever it is. The EQ isn't, so there is none.
        Commands = [SaveCommand],
    };

    // Opcode 27 applies an EQ here; it is a volume limiter on the Nova 5 and 3. After a save the headset is deaf for 1.5 s.
    private static readonly HeadsetFamily Nova7Gen2 = new()
    {
        Name = "Nova 7, second generation", Plug = "USB dongle", Interface = "mi_03", EventInterface = "mi_05", Poll = TimeSpan.FromSeconds(60), OwnerHasTested = OwnerHasTestedNova7Gen2,
        Queries =
        [
            new([0xB0], "status", 10, (m, d, r) =>
            {
                if (DongleStatus(d, r, battery: 2, most: 100, mix: m.HasMix ? 4 : 0) is string odd) return odd;
                if (r.Link != HeadsetLink.On) return null;
                // Fewer sources for these three: one that makes no sense is left out, without doubting the battery.
                m.Family.Put(r, 0xB2, d[7]); m.Family.Put(r, 0xB3, d[8]);
                r.MicMuted = d[9] <= 1 ? d[9] == 1 : null;
                return null;
            }),
            new([0x20], "settings", 4, (m, d, r) => m.Family.Put(r, 0x37, d[1]) & m.Family.Put(r, 0x39, d[2]) & m.Family.Put(r, 0x3A, d[3]) ? null : "settings out of range", HeadsetOn: true),
            new([0xA0], "power settings", 3, (m, d, r) => m.Family.Put(r, 0xA3, d[1]) & m.Family.Put(r, 0xAE, d[2]) ? null : "power settings out of range", HeadsetOn: true),
            new([0x32, 0x00], "EQ", 62, (_, d, r) => (r.Eq = TenthsOrNone.Decode(d[2..])) == null ? "EQ values out of range" : null, HeadsetOn: true),
            new([0xA6, 0x00], "EQ name", 64, (_, d, r) =>
            {
                r.EqNameIsOwn = d[2] == 1;
                r.EqName = EqFormat.Text(d[3..]); // an EQ can be without one
                return d[2] > 1 || (r.EqName == null && d[3] != 0) ? "no name" : null;
            }, HeadsetOn: true, NameFrom: 3),
        ],
        Event = (m, d, r) =>
        {
            if (d[0] != 0x52) return DongleEvent(m, d, r, most: 100);
            if (r.Link != HeadsetLink.On) return After.Nothing;
            r.MicMuted = d[2] <= 1 ? d[2] == 1 : null;
            return After.Show;
        },
        Settings = Nova7Settings,
        Commands = [SaveCommand],
        EncodeEq = (name, bands) => [new([0xA7, 0x00, 0x01, .. EqFormat.Name(name, 33)], 30), new([0x33, 0x00, .. TenthsOrNone.Encode(bands)], 30), new([0x27])],
        EqParts = [new([0xA7, 0x00, 0x01], 33), new([0x33, 0x00], Bands: TenthsOrNone), new([0x27])],
    };

    /// <summary>Bands, microphone volume, sidetone and limiter in one reply: the Nova 5 and 3 Wireless.</summary>
    private static Decoder BandsAndSettings(EqFormat format) => (m, d, r) =>
    {
        var bands = format.Decode(d.Slice(1, 60));
        if (bands == null) return "EQ values out of range";
        if (!(m.Family.Put(r, 0x37, d[61]) & m.Family.Put(r, 0x39, d[62]) & m.Family.Put(r, 0x27, d[63]))) return "settings out of range";
        r.Eq = bands;
        return null;
    };

    private static Func<string, IReadOnlyList<ParametricBand>, EqMessage[]> NameThenBands(EqFormat format) => (name, bands) =>
        [new([0xA5, 0x00, 0x01, .. EqFormat.Name(name, 33)], 600), new([0x33, .. format.Encode(bands)])];

    private static EqPart[] NameThenBandsParts(EqFormat format) => [new([0xA5, 0x00, 0x01], 33), new([0x33], Bands: format)];

    // Owners hear crackling when this one is asked regularly, and it reports every change by itself: no polling, ever.
    // 35 is its wireless mode, not a save: HeadsetControl sends it after every change, which this list must not copy.
    private static readonly HeadsetFamily Nova5 = new()
    {
        Name = "Nova 5", Plug = "USB dongle", Interface = "mi_03", EventInterface = "mi_05", Poll = null, OwnerHasTested = OwnerHasTestedNova5,
        Queries =
        [
            new([0xB0], "status", 7, (m, d, r) => DongleStatus(d, r, battery: 3, most: 100, mix: m.HasMix ? 5 : 0)), // byte 2 isn't the battery here
            new([0x20], "EQ and settings", 64, BandsAndSettings(HalfDb), HeadsetOn: true),
            new([0xA0], "power settings", 3, (m, d, r) => m.Family.Put(r, 0xA3, d[1]) & m.Family.Put(r, 0xAE, d[2]) ? null : "power settings out of range", HeadsetOn: true),
        ],
        Event = (m, d, r) => DongleEvent(m, d, r, most: 100),
        Settings =
        [
            new(0x37, "Microphone volume", Range(0, 15), Of(15)),
            new(0x39, "Sidetone", Range(0, 10), OffOr(10)),
            new(0x27, "Volume limiter", Switch, OnOff),
            new(0xAE, "Mute light", [0, 1, 4, 10], OffOr(10), 10),
            new(0xA3, "Turns off when idle", Minutes, AfterMinutes),
            new(0x35, "Wireless mode", Switch, v => v == 0 ? "Range" : "Speed", Told: false),
        ],
        Commands = [SaveCommand],
        EncodeEq = NameThenBands(HalfDb), EqParts = NameThenBandsParts(HalfDb),
    };

    private static readonly HeadsetFamily Nova3Wireless = new()
    {
        Name = "Nova 3 Wireless", Plug = "USB dongle", Interface = "mi_03", EventInterface = "mi_05", Poll = TimeSpan.FromSeconds(60), OwnerHasTested = OwnerHasTestedNova3Wireless,
        Queries =
        [
            new([0xB0], "status", 5, (m, d, r) => DongleStatus(d, r, battery: 3, most: 100, mix: 0)), // its mix values mean nothing without GG
            new([0x20], "EQ and settings", 64, BandsAndSettings(Tenths), HeadsetOn: true),
            new([0xA0], "power settings", 2, (m, d, r) => m.Family.Put(r, 0xA3, d[1]) ? null : "power settings out of range", HeadsetOn: true),
            new([0x52], "microphone", 3, (_, d, r) =>
            {
                if (d[2] is not (0 or 1 or 255)) return $"microphone state {d[2]}";
                r.MicMuted = d[2] == 255 ? null : d[2] == 1;
                return null;
            }, HeadsetOn: true),
        ],
        // Sources disagree on where the values are in its battery and link events, so those only say that it is time to ask.
        Event = (m, d, r) =>
        {
            switch (d[0])
            {
                case 0xB7 or 0xB9 or 0xBB: return After.AskStatus;
                case 0x52 when r.Link == HeadsetLink.On: r.MicMuted = d[2] <= 1 ? d[2] == 1 : null; return After.Show;
                default: return d[0] == 0x45 ? After.Nothing : DongleEvent(m, d, r, most: 100);
            }
        },
        Settings =
        [
            new(0x37, "Microphone volume", Range(0, 15), Of(15)),
            new(0x39, "Sidetone", Range(0, 10), OffOr(10)),
            new(0x27, "Volume limiter", Switch, OnOff),
            new(0xA3, "Turns off when idle", Minutes, AfterMinutes),
            new(0x35, "Longer range", Switch, OnOff, Told: false),
        ],
        Commands = [SaveCommand],
        EncodeEq = NameThenBands(Tenths), EqParts = NameThenBandsParts(Tenths),
    };

    // Sources don't agree on how this one wants to be spoken to, and it has nothing to tell but a version number. So nothing is asked,
    // and it is only opened when its owner has allowed writing.
    private static readonly HeadsetFamily Nova3 = new()
    {
        Name = "Nova 3 wired", Plug = "headset", Interface = "mi_04", Report = 0x06, Length = 64, Wireless = false, OwnerHasTested = OwnerHasTestedNova3,
        Settings = [new(0x37, "Microphone volume", Range(1, 10), Of(10)), new(0x39, "Sidetone", Range(0, 3), LowToHigh), new(0xAE, "Mute light", Range(0, 3), OffOr(3))],
        Commands = [.. Many("EQ", 0x33, 6, 8, 32), SaveCommand],
    };

    /// <summary>In order of preference when several are plugged in. The Nova Pro Wireless comes before all of them.</summary>
    public static readonly HeadsetModel[] All =
    [
        new(0x12CB, "Arctis Nova Pro (wired)", NovaProWired), new(0x12CD, "Arctis Nova Pro for Xbox (wired)", NovaProWired), new(0x12FA, "Arctis Nova Pro (wired)", NovaProWired),
        new(0x2244, "Arctis Nova Elite", NovaElite), new(0x2270, "Arctis Nova Elite", NovaElite),
        new(0x2290, "Arctis Nova Pro Omni", NovaProOmni),
        new(0x2202, "Arctis Nova 7", Nova7Gen1), new(0x2206, "Arctis Nova 7X", Nova7Gen1), new(0x220A, "Arctis Nova 7P", Nova7Gen1, HasMix: false, HasSidetone: false),
        new(0x223A, "Arctis Nova 7 Diablo IV", Nova7Gen1), new(0x227A, "Arctis Nova 7 World of Warcraft", Nova7Gen1),
        new(0x227E, "Arctis Nova 7 Gen 2", Nova7Gen2), new(0x229E, "Arctis Nova 7X Gen 2", Nova7Gen2), new(0x2298, "Arctis Nova 7P Gen 2", Nova7Gen2, HasMix: false, HasSidetone: false),
        // The first generation after its firmware update of January 2026, which gives it a new id and the new way of speaking.
        new(0x22A1, "Arctis Nova 7", Nova7Gen2), new(0x22A5, "Arctis Nova 7X", Nova7Gen2), new(0x22A7, "Arctis Nova 7P", Nova7Gen2, HasMix: false, HasSidetone: false),
        new(0x22A9, "Arctis Nova 7 Diablo IV", Nova7Gen2), new(0x22AB, "Arctis Nova 7 World of Warcraft", Nova7Gen2), new(0x22AD, "Arctis Nova 7X (white)", Nova7Gen2),
        new(0x2258, "Arctis Nova 7X (white)", Nova7XWhite),
        new(0x2232, "Arctis Nova 5", Nova5, HasMix: false), new(0x2253, "Arctis Nova 5X", Nova5), new(0x2264, "Arctis Nova 5X (white)", Nova5),
        new(0x2269, "Arctis Nova 3P Wireless", Nova3Wireless), new(0x226D, "Arctis Nova 3X Wireless", Nova3Wireless),
        new(0x12EC, "Arctis Nova 3 (wired)", Nova3),
    ];

    public static HeadsetModel? Find(ushort id) => All.FirstOrDefault(m => m.Id == id);
}

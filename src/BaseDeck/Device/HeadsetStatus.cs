using System.Text.Json.Nodes;

namespace BaseDeck.Device;

/// <summary>
/// What BaseDeck knows about the base station and headset, for the volume pipe's "headset" message.
/// Fields stay null until read; null fields are left out of the message rather than guessed.
/// </summary>
internal sealed class HeadsetStatus
{
    public bool Station { get; set; }
    public bool? HeadsetOn { get; set; }
    public int? Battery { get; set; }        // percent
    public bool? Charging { get; set; }
    public bool SpareKnown { get; set; }     // Spare has been read: null then means the slot is empty
    public int? Spare { get; set; }          // percent
    public NoiseMode? Noise { get; set; }
    public int? Transparency { get; set; }   // 1..10
    public int? Sidetone { get; set; }       // 0..3
    public int? MicVolume { get; set; }      // 1..10
    public bool? MicMuted { get; set; }

    public void SetPower(int battery, int? spare, bool online, bool charging)
    {
        HeadsetOn = online;
        if (online) { Battery = battery; Charging = charging; }
        SpareKnown = true;
        Spare = spare;
    }

    public void Apply(DeviceState s)
    {
        if (s.HeadsetBattery is int b) SetPower(b, s.SpareBattery, s.HeadsetOnline, s.HeadsetCharging);
        if (s.Noise is NoiseMode n) Noise = n;
        if (s.TransparencyLevel is int t and >= 1 and <= 10) Transparency = t;
        if (s.Sidetone is int st and >= 0 and <= 3) Sidetone = st;
        if (s.MicVolume is int mv and >= 1 and <= 10) MicVolume = mv;
        if (s.MicMuted is bool mm) MicMuted = mm;
    }

    public static string NoiseName(NoiseMode m) => m switch { NoiseMode.Anc => "anc", NoiseMode.Transparency => "transparency", _ => "off" };

    public static NoiseMode? ParseNoise(string? s) => s switch
    {
        "off" => NoiseMode.Off, "transparency" => NoiseMode.Transparency, "anc" => NoiseMode.Anc, _ => null,
    };

    /// <summary>The one place the "headset" message is built.</summary>
    public string ToJson()
    {
        var o = new JsonObject { ["type"] = "headset", ["version"] = 1, ["station"] = Station };
        if (!Station) return o.ToJsonString();
        if (HeadsetOn is bool on) o["headsetOn"] = on;
        if (HeadsetOn == true)
        {
            if (Battery is int b) o["battery"] = b;
            if (Charging is bool c) o["charging"] = c;
        }
        if (SpareKnown) o["spare"] = Spare;
        if (HeadsetOn == true)
        {
            if (Noise is NoiseMode n) o["anc"] = NoiseName(n);
            if (Transparency is int t) o["transparency"] = t;
            if (Sidetone is int st) o["sidetone"] = st;
            if (MicVolume is int mv) o["micVolume"] = mv;
            if (MicMuted is bool mm) o["micMuted"] = mm;
        }
        return o.ToJsonString();
    }
}

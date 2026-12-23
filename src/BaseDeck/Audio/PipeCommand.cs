using System.Text.Json;
using BaseDeck.Device;

namespace BaseDeck.Audio;

/// <summary>
/// A command from a volume-pipe client. Parsing is strict: a line that isn't a flat JSON object with a known
/// type and a sensible value is refused as a whole, never "corrected" (a corrected 5000 % would be full volume).
/// </summary>
internal abstract record PipeCommand
{
    /// <summary>The audio endpoint the client means, if it says so: a volume meant for another device isn't applied.</summary>
    public string? EndpointId { get; private init; }

    public sealed record Get : PipeCommand;
    public sealed record GetHeadset : PipeCommand;
    public sealed record SetVolume(int Percent) : PipeCommand;
    public sealed record StepVolume(int Delta) : PipeCommand;
    public sealed record Mute(bool Muted) : PipeCommand;
    public sealed record SetNoise(NoiseMode Mode) : PipeCommand;
    public sealed record SetSidetone(int Level) : PipeCommand;

    public static PipeCommand? Parse(ReadOnlySpan<byte> utf8)
    {
        string? type = null, mode = null, endpoint = null;
        double? percent = null, delta = null, level = null;
        bool? muted = null;
        try
        {
            var r = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 2 });
            if (!r.Read() || r.TokenType != JsonTokenType.StartObject) return null;
            var seen = new HashSet<string>();
            while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
            {
                string name = r.GetString()!;
                if (!seen.Add(name) || !r.Read()) return null; // a repeated member is ambiguous
                switch (r.TokenType)
                {
                    case JsonTokenType.StartObject or JsonTokenType.StartArray: return null; // flat objects only
                    case JsonTokenType.String when name == "type": type = r.GetString(); break;
                    case JsonTokenType.String when name == "mode": mode = r.GetString(); break;
                    case JsonTokenType.String when name == "endpointId": endpoint = r.GetString(); break;
                    case not JsonTokenType.Null when name == "endpointId": return null; // meant to limit the command, so don't guess
                    case JsonTokenType.Number when name == "percent": percent = Number(ref r); break;
                    case JsonTokenType.Number when name == "delta": delta = Number(ref r); break;
                    case JsonTokenType.Number when name == "level": level = Number(ref r); break;
                    case JsonTokenType.True or JsonTokenType.False when name == "muted": muted = r.GetBoolean(); break;
                }
            }
            if (r.TokenType != JsonTokenType.EndObject || r.Read()) return null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }

        PipeCommand? cmd = type switch
        {
            "get" => new Get(),
            "getHeadset" => new GetHeadset(),
            "set" when percent is >= 0 and <= 100 => new SetVolume((int)Math.Round(percent.Value)),
            "step" when delta is >= -100 and <= 100 => new StepVolume((int)Math.Round(delta.Value)),
            "mute" when muted is bool m => new Mute(m),
            "setAnc" when HeadsetStatus.ParseNoise(mode) is NoiseMode n => new SetNoise(n),
            "setSidetone" when level is >= 0 and <= 3 && level == Math.Floor(level.Value) => new SetSidetone((int)level.Value),
            _ => null,
        };
        return endpoint == null || cmd == null ? cmd : cmd with { EndpointId = endpoint };
    }

    private static double? Number(ref Utf8JsonReader r) => r.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
}

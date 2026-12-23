namespace BaseDeck.Presets;

/// <summary>
/// The presets that come with BaseDeck. They are its own: calculated by tools/design-presets.py, not taken from
/// SteelSeries or anyone else. Each is a correction for what published measurements of this headset by oratory1990 show
/// (too much around 125-250 Hz, a dip at 4 kHz), plus the character the preset is for. docs/presets.md explains both.
/// </summary>
internal static class BuiltInPresets
{
    public const string Category = "BaseDeck";

    //                                                                                32    64   125   250   500    1k    2k    4k    8k   16k
    public static IReadOnlyList<EqPreset> All { get; } =
    [
        Make("Balanced", "Evens out this headset's own sound",                       0.0,  1.0, -2.5, -1.5,  0.5,  0.0,  0.5,  2.0,  0.0,  0.0),
        Make("Warm", "Fuller and softer, easy for long sessions",                    1.5,  2.0,  0.0,  0.0,  0.0,  0.5,  0.0,  0.0, -2.5, -1.0),
        Make("Deep bass", "More rumble without the boom",                            4.0,  4.0, -2.0, -2.0,  0.0,  0.0,  0.0,  1.5, -0.5,  0.0),
        Make("Less boom", "For more boom than you like, or ANC off",                -0.5, -0.5, -5.0, -2.5,  0.5,  0.0,  0.5,  2.0,  0.0,  0.0),
        Make("Clear voices", "Calls, streams and podcasts",                         -5.0, -2.0, -4.5, -1.5,  0.5,  0.5,  3.0,  3.0,  0.0, -0.5),
        Make("Footsteps", "Games: less rumble, more detail",                        -6.0, -3.0, -5.0, -1.5,  0.5, -1.0,  2.0,  3.0, -1.0, -1.5),
        Make("Film", "Weight for effects, clear dialogue",                           2.5,  3.0, -3.0, -2.5, -0.5,  0.0,  1.5,  2.5, -0.5,  0.0),
        Make("Airy", "Lighter, with more sparkle",                                  -1.0,  0.0, -3.5, -2.5, -0.5,  0.0,  0.0,  2.0,  0.5,  2.5),
        Make("Soft treble", "Takes the edge off harsh sound",                        1.0,  1.5, -2.0, -1.0,  1.0,  0.5,  1.5,  2.0, -3.5, -1.0),
        Make("Quiet listening", "Keeps the bass at low volume",                      3.0,  2.5, -0.5, -0.5,  0.0,  0.0, -0.5,  1.0, -0.5,  0.5),
    ];

    private static EqPreset Make(string name, string description, params double[] gains) =>
        new() { Name = name, Description = description, Category = Category, Source = PresetSource.BuiltIn, Gains = gains };
}

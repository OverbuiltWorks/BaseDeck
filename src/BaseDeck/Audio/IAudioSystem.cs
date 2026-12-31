namespace BaseDeck.Audio;

/// <summary>A change on an endpoint: its mute and level, and whether this app made it.</summary>
internal readonly record struct EndpointChange(bool Muted, float Level, bool Own);

/// <summary>Windows' volume control of one audio endpoint. Getters return null when the endpoint doesn't answer.</summary>
internal interface IAudioEndpoint : IDisposable
{
    string Id { get; }
    string Name { get; }
    (float MinDb, float MaxDb)? Range { get; }
    float? Level { get; }
    bool? Muted { get; }
    bool SetLevel(float level);
    bool SetMuted(bool muted);
    /// <summary>Raised on a system thread.</summary>
    event Action<EndpointChange>? Changed;
}

/// <summary>The headset's endpoints among Windows' audio devices.</summary>
internal interface IAudioSystem : IDisposable
{
    /// <summary>The Nova Pro Wireless, or with a product id that other headset.</summary>
    IAudioEndpoint? FindHeadsetOutput(ushort? model = null);
    /// <summary>The same for its microphone.</summary>
    IAudioEndpoint? FindHeadsetInput(ushort? model = null);
    bool IsDefaultOutput(string id);
    /// <summary>An audio device came, went or changed state (system thread).</summary>
    event Action? DevicesChanged;
    /// <summary>The default output changed: its endpoint id (system thread).</summary>
    event Action<string?>? DefaultOutputChanged;
}

/// <summary>What the user does with Windows' own volume controls, when Windows can't act on it.</summary>
internal interface IVolumeInput : IDisposable
{
    /// <summary>While this is true, volume keys and the wheel over the speaker icon are taken over.</summary>
    Func<bool> Active { get; set; }
    /// <summary><see cref="Active"/> may give another answer now: start or stop listening.</summary>
    void ActiveChanged();
    /// <summary>Volume key or wheel: how many hardware steps louder, negative for quieter (input thread).</summary>
    event Action<int>? Stepped;
    /// <summary>A volume slider was moved: percent, and whether it certainly is Windows' own slider (input thread).</summary>
    event Action<int, bool>? SliderMoved;
    /// <summary>Windows reported a volume change it couldn't hold: find out what was asked for.</summary>
    void Poke();
}

namespace BaseDeck.Audio;

/// <summary>
/// Windows' level for the headset's microphone endpoint (-100..0 dB, works on this device unlike the output).
/// The headset's own mic gain has only 10 steps, so BaseDeck combines the two for 1 % steps:
/// the headset takes the next 10 % step up and Windows trims the rest.
/// </summary>
internal sealed class MicLevel(IAudioSystem audio) : IDisposable
{
    private IAudioEndpoint? _endpoint;
    private long _lookAgainAt;

    /// <summary>Whose microphone: null for the Nova Pro Wireless, otherwise the product id of another headset. Another one is looked for at once.</summary>
    public ushort? Model
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _lookAgainAt = 0;
            Dispose();
        }
    }

    /// <summary>Hardware step (1..10) for a combined percent.</summary>
    public static int HardwareStep(int percent) => Math.Clamp((int)Math.Ceiling(Math.Clamp(percent, 1, 100) / 10.0), 1, 10);

    /// <summary>Windows' level that, with <see cref="HardwareStep"/>, makes up a combined percent.</summary>
    public static float Trim(int percent) => Math.Clamp(percent, 1, 100) / (HardwareStep(percent) * 10f);

    public static int Combine(int hardwareStep, float scalar) => (int)Math.Round(Math.Clamp(hardwareStep, 1, 10) * 10 * Math.Clamp(scalar, 0, 1));

    public float? GetScalar() => Use(e => e.Level);

    public void SetScalar(float scalar) => Use<bool>(e => e.SetLevel(scalar) ? true : null);

    /// <summary>Muted in Windows, so for every program. The headset's own mute button is something else.</summary>
    public bool? Muted => Use(e => e.Muted);

    public void SetMuted(bool muted) => Use<bool>(e => e.SetMuted(muted) ? true : null);

    private T? Use<T>(Func<IAudioEndpoint, T?> action) where T : struct
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            // This is asked several times a second, and looking through all devices isn't free.
            if (_endpoint == null && Environment.TickCount64 < _lookAgainAt) return null;
            _endpoint ??= audio.FindHeadsetInput(Model);
            if (_endpoint == null) { _lookAgainAt = Environment.TickCount64 + 3000; return null; }
            if (action(_endpoint) is T result) return result;
            Dispose(); // endpoint went away: look it up again
        }
        return null;
    }

    public void Dispose()
    {
        _endpoint?.Dispose();
        _endpoint = null;
    }
}

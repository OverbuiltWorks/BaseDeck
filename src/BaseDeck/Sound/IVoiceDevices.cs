namespace BaseDeck.Sound;

/// <summary>A microphone or an output. <paramref name="Hardware"/> is the name of the device behind it, which a user can't change.</summary>
internal sealed record SoundDevice(string Id, string Name, string Hardware, bool IsHeadset = false)
{
    private static readonly string[] CableNames = ["VB-Audio", "Virtual Audio Cable", "Virtual Cable", "VoiceMeeter"];

    /// <summary>Carries sound from one program to another instead of playing it.</summary>
    public bool IsCable => CableNames.Any(n => Hardware.Contains(n, StringComparison.OrdinalIgnoreCase) || Name.Contains(n, StringComparison.OrdinalIgnoreCase));

    /// <summary>A mixer that plays on what it gets, and only does so when its own program is set up for that.</summary>
    public bool IsVoiceMeeter => Hardware.Contains("VoiceMeeter", StringComparison.OrdinalIgnoreCase) || Name.Contains("VoiceMeeter", StringComparison.OrdinalIgnoreCase);

    /// <summary>The ends of the same cable, or of the same sound card.</summary>
    public bool SameHardware(SoundDevice other) => string.Equals(Hardware, other.Hardware, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Why a microphone or output can't be used.</summary>
internal enum SoundProblem { Gone, Blocked, InUse, Other }

internal sealed class SoundDeviceException(SoundProblem problem, string message) : Exception(message)
{
    public SoundProblem Problem => problem;
}

/// <summary>An open microphone: 48 kHz, one channel, samples between -1 and 1. Reading never waits and allocates nothing.</summary>
internal interface IMicrophoneStream : IDisposable
{
    /// <summary>Signalled when there is something to read.</summary>
    WaitHandle Ready { get; }
    /// <summary>Returns how many samples it had, 0 when there are none yet.</summary>
    int Read(Span<float> to);
}

/// <summary>An open output: 48 kHz, one channel, which is played on both sides.</summary>
internal interface IOutputStream : IDisposable
{
    WaitHandle Ready { get; }
    /// <summary>How many samples can be written now.</summary>
    int Room { get; }
    void Write(ReadOnlySpan<float> samples);
}

/// <summary>Windows' microphones and outputs, or simulated ones. Opening and using a stream throws <see cref="SoundDeviceException"/>.</summary>
internal interface IVoiceDevices
{
    SoundDevice[] Microphones();
    SoundDevice[] Outputs();
    /// <summary>Id of the output Windows plays through.</summary>
    string? DefaultOutput();
    IMicrophoneStream OpenMicrophone(string id);
    IOutputStream OpenOutput(string id);
    /// <summary>Names of the other programs that are recording from this device now.</summary>
    string[] Listeners(string microphoneId);
    /// <summary>Tell Windows that the current thread carries sound, until the result is disposed.</summary>
    IDisposable? BoostThread();
}

/// <summary>Which devices are used, from what the user chose and what there is.</summary>
internal static class VoiceDevices
{
    /// <summary>The far end of a cable isn't offered: the voice would go round in circles.</summary>
    public static SoundDevice[] UsableMicrophones(SoundDevice[] all) => all.Where(d => !d.IsCable).ToArray();

    /// <summary>The headset itself isn't offered: you would hear yourself, late.</summary>
    public static SoundDevice[] UsableOutputs(SoundDevice[] all) => all.Where(d => !d.IsHeadset).OrderBy(d => d.IsCable ? 0 : 1).ToArray();

    public static SoundDevice? Microphone(SoundDevice[] all, string? chosen) =>
        UsableMicrophones(all).FirstOrDefault(d => chosen == null ? d.IsHeadset : d.Id == chosen);

    public static SoundDevice? Output(SoundDevice[] all, string? chosen) =>
        chosen != null ? UsableOutputs(all).FirstOrDefault(d => d.Id == chosen) : FindCable(all);

    /// <summary>
    /// VB-CABLE before others. It has two inputs of which only one works at a time: the one for speakers is the usual one.
    /// VoiceMeeter is never taken by itself.
    /// </summary>
    private static SoundDevice? FindCable(SoundDevice[] all) => all
        .Where(d => d.IsCable && !d.IsVoiceMeeter)
        .OrderBy(d => d.Hardware.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(d => d.Name.Contains("16", StringComparison.Ordinal) ? 1 : 0)
        .FirstOrDefault();

    /// <summary>What to choose in the other program: the end of the cable that looks like a microphone.</summary>
    public static SoundDevice? FarEnd(SoundDevice output, SoundDevice[] microphones) =>
        output.IsCable ? microphones.FirstOrDefault(m => m.IsCable && m.SameHardware(output)) : null;
}

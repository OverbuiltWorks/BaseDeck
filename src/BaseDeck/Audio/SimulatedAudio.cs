namespace BaseDeck.Audio;

/// <summary>Stand-in for Windows' audio devices, for `--demo` and the tests.</summary>
internal sealed class SimulatedAudio : IAudioSystem
{
    public sealed class Endpoint(string id, string name) : IAudioEndpoint
    {
        private float _level = 1;
        private bool _muted;
        public string Id => id;
        public string Name => name;
        public bool Gone { get; set; }
        /// <summary>Does the slider stay where it is put? (Not on the real 12E0.)</summary>
        public bool Holds { get; set; }
        public (float MinDb, float MaxDb)? Range { get; set; } = (0, 0);
        public float? Level => Gone ? null : _level;
        public bool? Muted => Gone ? null : _muted;
        public bool SetLevel(float level) => Change(_muted, level, true);
        public bool SetMuted(bool muted) => Change(muted, _level, true);
        public event Action<EndpointChange>? Changed;
        /// <summary>Another program or Windows itself changes the endpoint.</summary>
        public bool Change(bool muted, float level, bool own = false)
        {
            if (Gone) return false;
            _muted = muted;
            if (Holds) _level = level;
            Changed?.Invoke(new EndpointChange(muted, _level, own));
            return true;
        }
        public void Dispose() { }
    }

    public Endpoint? Output { get; set; } = new("sim-out", "Headphones (Arctis Nova Pro Wireless)");
    public Endpoint? Input { get; set; } = new("sim-in", "Microphone (Arctis Nova Pro Wireless)") { Holds = true };
    public string? DefaultId { get; set; } = "sim-out";

    public ushort? Asked;
    public IAudioEndpoint? FindHeadsetOutput(ushort? model = null) { Asked = model; return Output; }
    public IAudioEndpoint? FindHeadsetInput() => Input;
    public bool IsDefaultOutput(string id) => id == DefaultId;
    public event Action? DevicesChanged;
    public event Action<string?>? DefaultOutputChanged;
    public void RaiseDevicesChanged() => DevicesChanged?.Invoke();
    public void SetDefault(string? id) { DefaultId = id; DefaultOutputChanged?.Invoke(id); }
    public void Dispose() { }
}

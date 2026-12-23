using System.Diagnostics;

namespace BaseDeck.Sound;

/// <summary>
/// Stand-in for Windows' microphones and outputs, for `--demo` and the tests. Nothing is recorded and nothing is heard:
/// the microphone hears a made-up voice in noise. Time goes by itself, or in the tests by <see cref="Advance"/>.
/// </summary>
internal sealed class SimulatedVoice : IVoiceDevices
{
    public const string HeadsetMicrophone = "sim-voice-mic", HeadsetOutput = "sim-voice-out", CableInput = "sim-cable-in", CableOutput = "sim-cable-out";

    public List<SoundDevice> MicrophoneList { get; } =
    [
        new(HeadsetMicrophone, "Microphone (Arctis Nova Pro Wireless)", "Arctis Nova Pro Wireless", IsHeadset: true),
        new("sim-voice-webcam", "Microphone (HD Webcam)", "HD Webcam"),
    ];
    public List<SoundDevice> OutputList { get; } =
    [
        new(HeadsetOutput, "Headphones (Arctis Nova Pro Wireless)", "Arctis Nova Pro Wireless", IsHeadset: true),
        new("sim-voice-speakers", "Speakers (Realtek Audio)", "Realtek Audio"),
    ];

    private readonly bool _realTime;
    private readonly object _lock = new();
    private readonly List<Stream> _open = new();

    public SimulatedVoice(bool cable = true, bool realTime = true)
    {
        _realTime = realTime;
        if (cable) InstallCable();
    }

    public void InstallCable()
    {
        MicrophoneList.Add(new(CableOutput, "CABLE Output (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable"));
        OutputList.Add(new("sim-cable-16", "CABLE In 16ch (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable"));
        OutputList.Add(new(CableInput, "CABLE Input (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable"));
    }

    /// <summary>Why a device can't be opened, for the tests.</summary>
    public Func<string, SoundProblem?> Refuse { get; set; } = _ => null;
    public string? DefaultId { get; set; } = HeadsetOutput;
    public string[] ListeningPrograms { get; set; } = [];
    /// <summary>What the microphone hears at a sample number.</summary>
    public Func<long, float> Hears { get; set; } = Voice;
    /// <summary>How fast the clocks of microphones and outputs run.</summary>
    public double MicrophoneSpeed { get; set; } = 1;
    public double OutputSpeed { get; set; } = 1;
    /// <summary>Windows' sound service doesn't answer.</summary>
    public bool ServiceDown { get; set; }
    /// <summary>The microphone is open but sends nothing.</summary>
    public bool Stalled { get; set; }

    public int MicrophonesOpened { get; private set; }
    public int MostMicrophonesAtOnce { get; private set; }
    public int OpenMicrophones { get { lock (_lock) return _open.Count(s => s is Mic); } }
    public int OpenOutputs { get { lock (_lock) return _open.Count(s => s is Out); } }
    /// <summary>What was played, by output (the last 30 seconds at most).</summary>
    public Dictionary<string, List<float>> Played { get; } = new();

    public SoundDevice[] Microphones() => List(MicrophoneList);
    public SoundDevice[] Outputs() => List(OutputList);
    private SoundDevice[] List(List<SoundDevice> devices)
    {
        if (ServiceDown) throw new SoundDeviceException(SoundProblem.Other, "The sound service doesn't answer.");
        lock (_lock) return [.. devices];
    }
    public string? DefaultOutput() => DefaultId;
    public string[] Listeners(string microphoneId) { ListenersAsked++; return ListeningPrograms; }
    public int ListenersAsked { get; private set; }
    public IDisposable? BoostThread() => null;

    public IMicrophoneStream OpenMicrophone(string id)
    {
        lock (_lock) { MicrophonesOpened++; return Add(new Mic(this, id), MicrophoneList); }
    }

    public IOutputStream OpenOutput(string id)
    {
        lock (_lock) { Played.TryAdd(id, new()); return Add(new Out(this, id), OutputList); }
    }

    private T Add<T>(T stream, List<SoundDevice> among) where T : Stream
    {
        if (among.All(d => d.Id != stream.Id)) throw new SoundDeviceException(SoundProblem.Gone, "Not there.");
        if (Refuse(stream.Id) is { } problem) throw new SoundDeviceException(problem, problem.ToString());
        _open.Add(stream);
        MostMicrophonesAtOnce = Math.Max(MostMicrophonesAtOnce, _open.Count(s => s is Mic));
        if (_realTime) stream.Run();
        return stream;
    }

    public void Unplug(string id)
    {
        lock (_lock)
        {
            MicrophoneList.RemoveAll(d => d.Id == id);
            OutputList.RemoveAll(d => d.Id == id);
            foreach (var s in _open.Where(s => s.Id == id)) s.Fail();
        }
    }

    /// <summary>Let time go by for all open devices.</summary>
    public void Advance(double seconds) { lock (_lock) foreach (var s in _open) s.Advance(seconds); }

    /// <summary>A made-up voice: syllables of a hummed tone for 2.4 of every 3 seconds, and noise all the time.</summary>
    public static float Voice(long n)
    {
        double t = n / (double)VoiceChain.Rate;
        uint r = (uint)(n * 2654435761); r ^= r >> 15; r *= 2246822519; r ^= r >> 13;
        double noise = 0.012 * (r / 2147483648.0 - 1);
        double talk = t % 3 < 2.4 ? 0.5 - 0.5 * Math.Cos(2 * Math.PI * 4 * t) : 0;
        if (talk < 1e-6) return (float)noise;
        double phase = 2 * Math.PI * (135 * t - 4 * Math.Cos(2 * Math.PI * 0.8 * t)), v = 0;
        for (int h = 1; h <= 16; h++) v += Math.Sin(h * phase) / h;
        return (float)(0.12 * talk * v + noise);
    }

    private abstract class Stream(SimulatedVoice owner, string id) : IDisposable
    {
        protected readonly SimulatedVoice Owner = owner;
        private readonly AutoResetEvent _ready = new(true);
        private Timer? _timer;
        protected bool Failed;
        public string Id => id;
        public WaitHandle Ready => _ready;

        public void Run()
        {
            var clock = Stopwatch.StartNew();
            double last = 0;
            _timer = new Timer(_ =>
            {
                lock (Owner._lock) { double now = clock.Elapsed.TotalSeconds; Advance(now - last); last = now; }
            }, null, 10, 10);
        }

        public void Fail() { Failed = true; _ready.Set(); }
        public void Advance(double seconds) { Elapse(seconds); _ready.Set(); }
        protected abstract void Elapse(double seconds);
        protected void ThrowIfFailed() { if (Failed) throw new SoundDeviceException(SoundProblem.Gone, "Unplugged."); }

        public void Dispose()
        {
            _timer?.Dispose();
            lock (Owner._lock) Owner._open.Remove(this);
        }
    }

    private sealed class Mic(SimulatedVoice owner, string id) : Stream(owner, id), IMicrophoneStream
    {
        private double _waiting;
        private long _at;
        protected override void Elapse(double seconds) { if (!Owner.Stalled) _waiting += seconds * VoiceChain.Rate * Owner.MicrophoneSpeed; }

        public int Read(Span<float> to)
        {
            lock (Owner._lock)
            {
                ThrowIfFailed();
                int n = Math.Min(to.Length, (int)_waiting);
                for (int i = 0; i < n; i++) to[i] = Owner.Hears(_at++);
                _waiting -= n;
                return n;
            }
        }
    }

    private sealed class Out(SimulatedVoice owner, string id) : Stream(owner, id), IOutputStream
    {
        private const int Buffer = 1440;
        private double _queued;
        protected override void Elapse(double seconds) => _queued = Math.Max(0, _queued - seconds * VoiceChain.Rate * Owner.OutputSpeed);

        public int Room { get { lock (Owner._lock) { ThrowIfFailed(); return Buffer - (int)Math.Ceiling(_queued); } } }

        public void Write(ReadOnlySpan<float> samples)
        {
            lock (Owner._lock)
            {
                ThrowIfFailed();
                var played = Owner.Played[Id];
                if (played.Count > 30 * VoiceChain.Rate) played.RemoveRange(0, 10 * VoiceChain.Rate);
                played.AddRange(samples);
                _queued += samples.Length;
            }
        }
    }
}

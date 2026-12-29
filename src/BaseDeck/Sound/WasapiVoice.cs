using System.Diagnostics;
using System.Runtime.InteropServices;
using BaseDeck.Audio;

namespace BaseDeck.Sound;

/// <summary>
/// The real <see cref="IVoiceDevices"/>: Windows' shared audio streams, 48 kHz, driven by events. Windows converts to
/// what the device wants. Streams are opened, used and closed on one thread.
/// </summary>
internal sealed class WasapiVoice : IVoiceDevices
{
    private static readonly PropertyKey DeviceInterfaceName = new(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);

    public SoundDevice[] Microphones() => List(EDataFlow.Capture);
    public SoundDevice[] Outputs() => List(EDataFlow.Render);

    private static T WithDevices<T>(Func<IMMDeviceEnumerator, T> use)
    {
        var e = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try { return use(e); }
        finally { Marshal.ReleaseComObject(e); }
    }

    private static SoundDevice[] List(EDataFlow flow) => WithDevices(e =>
    {
        var list = new List<SoundDevice>();
        // No list isn't the same as an empty one: that would say there is no cable.
        Check(e.EnumAudioEndpoints(flow, CoreAudioNative.DEVICE_STATE_ACTIVE, out var all), "Listing the devices");
        try
        {
            if (all.GetCount(out int n) != 0) return [];
            for (int i = 0; i < n; i++)
            {
                if (all.Item(i, out var d) != 0 || d == null) continue;
                try
                {
                    if (d.GetId(out var id) != 0) continue;
                    string name = CoreAudioNative.FriendlyName(d) ?? "Unnamed device";
                    list.Add(new(id, name, CoreAudioNative.ReadString(d, DeviceInterfaceName) ?? name, WindowsAudio.IsAnyHeadset(CoreAudioNative.DevicePath(d), name)));
                }
                finally { Marshal.ReleaseComObject(d); }
            }
        }
        finally { Marshal.ReleaseComObject(all); }
        return list.ToArray();
    });

    public string? DefaultOutput() => WithDevices(e =>
    {
        if (e.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var d) != 0 || d == null) return null;
        try { return d.GetId(out var id) == 0 ? id : null; }
        finally { Marshal.ReleaseComObject(d); }
    });

    public IMicrophoneStream OpenMicrophone(string id) => new Microphone(id);
    public IOutputStream OpenOutput(string id) => new Output(id);

    public string[] Listeners(string microphoneId) => WithDevices(e =>
    {
        if (e.GetDevice(microphoneId, out var d) != 0 || d == null) return Array.Empty<string>();
        var release = new List<object> { d };
        try
        {
            var iid = typeof(ISessionManager2).GUID;
            if (d.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var o) != 0) return [];
            release.Add(o);
            if (((ISessionManager2)o).GetSessionEnumerator(out var sessions) != 0) return [];
            release.Add(sessions);
            if (sessions.GetCount(out int n) != 0) return [];
            var names = new List<string>();
            for (int i = 0; i < n; i++)
            {
                if (sessions.GetSession(i, out var raw) != 0 || raw == null) continue;
                release.Add(raw);
                if (raw is not ISessionControl2 s) continue;
                if (s.GetState(out int state) != 0 || state != 1 || s.GetProcessId(out int pid) < 0 || pid == 0 || pid == Environment.ProcessId) continue;
                try { using var p = Process.GetProcessById(pid); names.Add(p.ProcessName); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* just closed */ }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally { foreach (var o in release) Marshal.ReleaseComObject(o); }
    });

    // ---- The audio thread's priority ------------------------------------------------------------------------------------

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref int index);
    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

    private sealed class Boost(IntPtr handle) : IDisposable { public void Dispose() => AvRevertMmThreadCharacteristics(handle); }

    public IDisposable? BoostThread()
    {
        int index = 0;
        var handle = AvSetMmThreadCharacteristicsW("Pro Audio", ref index);
        return handle == 0 ? null : new Boost(handle);
    }

    // ---- Streams --------------------------------------------------------------------------------------------------------

    private const int BufferEmpty = 0x08890001, Silent = 2;

    private static void Check(int hr, string what)
    {
        if (hr >= 0) return;
        var problem = unchecked((uint)hr) switch
        {
            0x80070005 => SoundProblem.Blocked,                                         // access denied: the privacy settings
            0x8889000A => SoundProblem.InUse,                                           // AUDCLNT_E_DEVICE_IN_USE: used exclusively
            0x88890004 or 0x88890026 or 0x88890010 or 0x80070490 => SoundProblem.Gone,  // invalidated, resources invalidated, service stopped, not found
            _ => SoundProblem.Other,
        };
        throw new SoundDeviceException(problem, $"{what} failed (0x{hr:X8}).");
    }

    private abstract unsafe class Stream : IDisposable
    {
        // Event driven; Windows converts format and rate, with its better converter; and a volume set in the mixer is not kept.
        private const uint Flags = 0x40000 | 0x80000000 | 0x08000000 | 0x80000;
        private readonly AutoResetEvent _ready = new(false);
        private readonly List<object> _com = new();
        protected readonly IAudioClient2 Client;
        protected readonly int Frames;
        public WaitHandle Ready => _ready;

        protected Stream(string id, int channels, int milliseconds)
        {
            try
            {
                var devices = Keep((IMMDeviceEnumerator)new MMDeviceEnumeratorCom());
                Check(devices.GetDevice(id, out var device), "Finding the device");
                Keep(device);
                Check(device.GetState(out int state), "Asking for the device");
                if (state != CoreAudioNative.DEVICE_STATE_ACTIVE) throw new SoundDeviceException(SoundProblem.Gone, "The device isn't connected.");
                var iid = typeof(IAudioClient2).GUID;
                Check(device.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var o), "Opening the device");
                Client = (IAudioClient2)Keep(o);
                // Not as a call: Windows would add its own voice processing, and turn other programs down.
                var properties = new ClientProperties { Size = sizeof(ClientProperties), Category = 0 };
                Check(Client.SetClientProperties(&properties), "Setting up the device");
                var format = new WaveFormat { Tag = 3, Channels = (ushort)channels, Rate = VoiceChain.Rate, BytesPerSecond = VoiceChain.Rate * 4 * channels, FrameBytes = (ushort)(4 * channels), Bits = 32 };
                Check(Client.Initialize(0, Flags, milliseconds * 10_000L, 0, &format, null), "Starting the device");
                Check(Client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle()), "Setting up the device");
                Check(Client.GetBufferSize(out Frames), "Asking for the buffer");
            }
            catch { Dispose(); throw; }
        }

        protected T Service<T>() where T : class
        {
            var iid = typeof(T).GUID;
            Check(Client.GetService(ref iid, out var o), "Opening the stream");
            return (T)Keep(o);
        }

        /// <summary>When a call starts, Windows turns down all other sound, by 80 % unless told otherwise. The voice in the cable isn't other sound.</summary>
        protected void KeepLoudInCalls()
        {
            var iid = new Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"); // IAudioSessionControl
            int hr = Client.GetService(ref iid, out var o);
            if (hr >= 0) hr = Keep(o) is ISessionControl2 s ? s.SetDuckingPreference(1) : unchecked((int)0x80004002);
            if (hr < 0) App.Log($"Voice: Windows may turn it down during calls (0x{hr:X8})."); // no reason to be silent
        }

        private T Keep<T>(T o) where T : class { _com.Add(o); return o; }

        public void Dispose()
        {
            try { Client?.Stop(); } catch (Exception e) when (e is COMException or InvalidComObjectException) { /* the device went first */ }
            for (int i = _com.Count - 1; i >= 0; i--) Marshal.ReleaseComObject(_com[i]);
            _com.Clear();
            _ready.Dispose();
        }
    }

    private sealed unsafe class Microphone : Stream, IMicrophoneStream
    {
        private readonly IAudioCaptureClient _capture = null!;
        private readonly float[] _rest;
        private int _from, _have;

        public Microphone(string id) : base(id, channels: 1, milliseconds: 100)
        {
            _rest = new float[Frames + VoiceChain.Frame];
            try
            {
                _capture = Service<IAudioCaptureClient>();
                Check(Client.Start(), "Starting the microphone");
            }
            catch { Dispose(); throw; }
        }

        public int Read(Span<float> to)
        {
            int given = 0;
            while (given < to.Length)
            {
                if (_have == 0 && !Fetch()) break;
                int n = Math.Min(_have, to.Length - given);
                _rest.AsSpan(_from, n).CopyTo(to[given..]);
                _from += n; _have -= n; given += n;
            }
            return given;
        }

        /// <summary>Windows gives packets that have to be taken whole.</summary>
        private bool Fetch()
        {
            int hr = _capture.GetBuffer(out float* data, out int frames, out int flags, out _, out _);
            Check(hr, "Reading the microphone");
            if (hr == BufferEmpty) return false;
            int n = Math.Min(frames, _rest.Length);
            if ((flags & Silent) != 0) _rest.AsSpan(0, n).Clear();
            else new ReadOnlySpan<float>(data, n).CopyTo(_rest);
            Check(_capture.ReleaseBuffer(frames), "Reading the microphone");
            _from = 0;
            _have = n;
            return n > 0;
        }
    }

    private sealed unsafe class Output : Stream, IOutputStream
    {
        private readonly IAudioRenderClient _render = null!;

        public Output(string id) : base(id, channels: 2, milliseconds: 20)
        {
            try
            {
                _render = Service<IAudioRenderClient>();
                KeepLoudInCalls();
                // Full of silence before it starts, so that it doesn't begin with a gap.
                Check(_render.GetBuffer(Frames, out _), "Filling the output");
                Check(_render.ReleaseBuffer(Frames, Silent), "Filling the output");
                Check(Client.Start(), "Starting the output");
            }
            catch { Dispose(); throw; }
        }

        public int Room
        {
            get
            {
                Check(Client.GetCurrentPadding(out int waiting), "Asking the output");
                return Frames - waiting;
            }
        }

        public void Write(ReadOnlySpan<float> samples)
        {
            Check(_render.GetBuffer(samples.Length, out float* to), "Writing to the output");
            for (int i = 0; i < samples.Length; i++) to[2 * i] = to[2 * i + 1] = samples[i];
            Check(_render.ReleaseBuffer(samples.Length, 0), "Writing to the output");
        }
    }

    // ---- Windows' interfaces: all methods in their order, also the ones that aren't used ----------------------------------

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public int Rate, BytesPerSecond;
        public ushort FrameBytes, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientProperties { public int Size, Offload, Category, Options; }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IAudioClient2
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, WaveFormat* format, Guid* session);
        [PreserveSig] int GetBufferSize(out int frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out int frames);
        [PreserveSig] int IsFormatSupported(int shareMode, WaveFormat* format, WaveFormat** closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long shortest);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ClientProperties* properties);
        [PreserveSig] int GetBufferSizeLimits(WaveFormat* format, int eventDriven, out long shortest, out long longest);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out float* data, out int frames, out int flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(int frames);
        [PreserveSig] int GetNextPacketSize(out int frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(int frames, out float* data);
        [PreserveSig] int ReleaseBuffer(int frames, int flags);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator sessions);
        // The rest of it isn't used, and nothing comes after it.
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(IntPtr group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out int id);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(int optOut);
    }
}

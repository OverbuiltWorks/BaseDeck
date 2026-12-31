using System.Runtime.InteropServices;

namespace BaseDeck.Audio;

/// <summary>
/// The real <see cref="IAudioSystem"/>. The headset's endpoints are recognised by the USB device behind them
/// (SteelSeries vendor id and a supported product id), not by name: a headset that is also paired over
/// Bluetooth, or a renamed device, can carry the same name.
/// </summary>
internal sealed class WindowsAudio : IAudioSystem
{
    private const string NameMatch = "Arctis Nova Pro Wireless";
    private readonly IMMDeviceEnumerator _enum = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
    private readonly NotificationClient _notify;
    private bool _disposed;

    public event Action? DevicesChanged;
    public event Action<string?>? DefaultOutputChanged;

    public WindowsAudio()
    {
        _notify = new NotificationClient(this);
        _enum.RegisterEndpointNotificationCallback(_notify);
    }

    public IAudioEndpoint? FindHeadsetOutput(ushort? model = null) => Find(EDataFlow.Render, model);
    public IAudioEndpoint? FindHeadsetInput(ushort? model = null) => Find(EDataFlow.Capture, model);

    public bool IsDefaultOutput(string id) => id == DefaultOutputId();

    private string? DefaultOutputId()
    {
        if (_disposed || _enum.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var d) != 0 || d == null) return null;
        try { return d.GetId(out var id) == 0 ? id : null; }
        finally { Marshal.ReleaseComObject(d); }
    }

    /// <summary>
    /// Is this endpoint the headset's? <paramref name="devicePath"/> looks like "{1}.USB\VID_1038&amp;PID_12E0&amp;MI_00\…".
    /// Only when Windows doesn't say what device is behind it does the name decide.
    /// </summary>
    internal static bool IsHeadset(string? devicePath, string? name, ushort? model = null)
    {
        if (string.IsNullOrEmpty(devicePath))
            return model == null && name?.Contains(NameMatch, StringComparison.OrdinalIgnoreCase) == true;
        return (model is ushort one ? [one] : Device.NovaProDevice.ProductIds).Any(pid =>
            devicePath.Contains($@"USB\VID_{Device.NovaProDevice.VendorId:X4}&PID_{pid:X4}", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Any headset BaseDeck knows, also one it only reads: its microphone is the one to use.</summary>
    internal static bool IsAnyHeadset(string? devicePath, string? name) =>
        IsHeadset(devicePath, name) || Device.Models.HeadsetModels.All.Any(m => IsHeadset(devicePath, name, m.Id));

    private IAudioEndpoint? Find(EDataFlow flow, ushort? model)
    {
        if (_disposed || _enum.EnumAudioEndpoints(flow, CoreAudioNative.DEVICE_STATE_ACTIVE, out var coll) != 0 || coll == null) return null;
        string? defaultId = flow == EDataFlow.Render ? DefaultOutputId() : null;
        Endpoint? found = null;
        try
        {
            if (coll.GetCount(out var n) != 0) return null;
            for (int i = 0; i < n; i++)
            {
                if (coll.Item(i, out var d) != 0 || d == null) continue;
                try
                {
                    var name = CoreAudioNative.FriendlyName(d);
                    if (!IsHeadset(CoreAudioNative.DevicePath(d), name, model) || d.GetId(out var id) != 0) continue;
                    // Two base stations: prefer the one that is playing.
                    if (found != null && id != defaultId) continue;
                    var iid = CoreAudioNative.IID_IAudioEndpointVolume;
                    if (d.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var o) != 0 || o == null) continue;
                    found?.Dispose();
                    found = new Endpoint((IAudioEndpointVolume)o, id, name ?? NameMatch);
                }
                finally { Marshal.ReleaseComObject(d); }
            }
        }
        finally { Marshal.ReleaseComObject(coll); }
        return found;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _enum.UnregisterEndpointNotificationCallback(_notify); } catch (Exception e) { App.Log(e); }
        Marshal.ReleaseComObject(_enum);
    }

    private sealed class Endpoint : IAudioEndpoint, IAudioEndpointVolumeCallback
    {
        private static Guid Ctx = new("6E3F1D2A-8A1B-4C55-9A6B-2E7C0D9B1A11");
        private readonly IAudioEndpointVolume _vol;
        private Action<EndpointChange>? _changed;
        private bool _disposed;

        public string Id { get; }
        public string Name { get; }

        public Endpoint(IAudioEndpointVolume vol, string id, string name) { _vol = vol; Id = id; Name = name; }

        private T? Try<T>(Func<T?> get) where T : struct
        {
            if (_disposed) return null;
            try { return get(); } catch (Exception e) when (e is COMException or InvalidComObjectException) { return null; }
        }

        public (float MinDb, float MaxDb)? Range => Try<(float, float)>(() => _vol.GetVolumeRange(out var a, out var b, out _) == 0 ? (a, b) : null);
        public float? Level => Try<float>(() => _vol.GetMasterVolumeLevelScalar(out var s) == 0 && float.IsFinite(s) ? s : null);
        public bool? Muted => Try<bool>(() => _vol.GetMute(out var m) == 0 ? m : null);
        public bool SetLevel(float level) =>
            float.IsFinite(level) && Try<bool>(() => _vol.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref Ctx) == 0) == true;
        public bool SetMuted(bool muted) => Try<bool>(() => _vol.SetMute(muted, ref Ctx) >= 0) == true;

        public event Action<EndpointChange>? Changed
        {
            add
            {
                bool first = _changed == null;
                _changed += value;
                if (first && !_disposed) _vol.RegisterControlChangeNotify(this);
            }
            remove
            {
                _changed -= value;
                if (_changed == null && !_disposed) Try<bool>(() => _vol.UnregisterControlChangeNotify(this) == 0);
            }
        }

        // AUDIO_VOLUME_NOTIFICATION_DATA: GUID context; BOOL muted; float master; …
        int IAudioEndpointVolumeCallback.OnNotify(IntPtr data)
        {
            try
            {
                float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
                _changed?.Invoke(new EndpointChange(Marshal.ReadInt32(data, 16) != 0, level, Marshal.PtrToStructure<Guid>(data) == Ctx));
            }
            catch (Exception e) { App.Log(e); }
            return 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_changed != null) Try<bool>(() => _vol.UnregisterControlChangeNotify(this) == 0);
            _changed = null;
            _disposed = true;
            Marshal.ReleaseComObject(_vol);
        }
    }

    /// <summary>Device changes arrive on a COM thread.</summary>
    private sealed class NotificationClient(WindowsAudio owner) : IMMNotificationClient
    {
        private int Kick()
        {
            try { if (!owner._disposed) owner.DevicesChanged?.Invoke(); }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
        public int OnDeviceStateChanged(string id, int state) => Kick();
        public int OnDeviceAdded(string id) => Kick();
        public int OnDeviceRemoved(string id) => Kick();
        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id)
        {
            try { if (!owner._disposed && flow == EDataFlow.Render && role == ERole.Multimedia) owner.DefaultOutputChanged?.Invoke(id); }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;
    }
}

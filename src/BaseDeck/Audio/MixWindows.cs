using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

namespace BaseDeck.Audio;

// Audio sessions: the lines of Windows' volume mixer. Methods in the order of audiopolicy.h; a derived interface repeats
// those of its base. Event contexts may be null, so they are pointers.

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification notify);
    [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification notify);
    [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string? session, IAudioVolumeDuckNotification notify);
    [PreserveSig] int UnregisterDuckNotification(IAudioVolumeDuckNotification notify);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object control);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr context);
    [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
    [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context);
    [PreserveSig] int GetGroupingParam(out Guid group);
    [PreserveSig] int SetGroupingParam(ref Guid group, IntPtr context);
    [PreserveSig] int RegisterAudioSessionNotification(IAudioSessionEvents events);
    [PreserveSig] int UnregisterAudioSessionNotification(IAudioSessionEvents events);
    [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, ref Guid context);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[ComImport, Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEvents
{
    [PreserveSig] int OnDisplayNameChanged(IntPtr name, IntPtr context);
    [PreserveSig] int OnIconPathChanged(IntPtr path, IntPtr context);
    [PreserveSig] int OnSimpleVolumeChanged(float level, int muted, IntPtr context);
    [PreserveSig] int OnChannelVolumeChanged(int count, IntPtr levels, int changed, IntPtr context);
    [PreserveSig] int OnGroupingParamChanged(IntPtr group, IntPtr context);
    [PreserveSig] int OnStateChanged(int state);
    [PreserveSig] int OnSessionDisconnected(int reason);
}

[ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionNotification
{
    [PreserveSig] int OnSessionCreated([MarshalAs(UnmanagedType.IUnknown)] object control);
}

[ComImport, Guid("C3B284D4-6D39-4359-B3CF-B56DDB3BB39C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioVolumeDuckNotification
{
    [PreserveSig] int OnVolumeDuckNotification(IntPtr session, int calls);
    [PreserveSig] int OnVolumeUnduckNotification(IntPtr session);
}

/// <summary>
/// The real <see cref="IMixSystem"/>. Create and use it on one background (MTA) thread: Windows reports nothing otherwise.
/// Reports arrive on Windows' own threads, where nothing may be waited for or let go of, so they are only passed on.
/// </summary>
internal sealed class WindowsMixSystem : IMixSystem
{
    private const int Active = 1, Expired = 2;
    private static Guid _context = new("9C1F6B52-0B0E-4C0C-8E57-5D1E3D0E4A77"); // marks changes as ours

    private readonly IMMDeviceEnumerator _enum = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
    private readonly Listener _listener;
    private readonly ConcurrentQueue<object> _created = new();
    private IAudioSessionManager2? _manager;
    private string? _endpoint;
    private bool _registered, _registeredDuck;

    public event Action<MixSignal>? Signal;

    public WindowsMixSystem() => _listener = new(this);

    private static IAudioSessionManager2? Manager(IMMDevice device)
    {
        var iid = typeof(IAudioSessionManager2).GUID;
        return device.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var o) == 0 ? o as IAudioSessionManager2 : null;
    }

    public bool Open(string endpointId)
    {
        Close();
        if (_enum.GetDevice(endpointId, out var device) != 0 || device == null) return false;
        try
        {
            if (device.GetState(out var state) != 0 || state != CoreAudioNative.DEVICE_STATE_ACTIVE || (_manager = Manager(device)) == null) return false;
        }
        finally { Marshal.ReleaseComObject(device); }
        _endpoint = endpointId;
        // First this, then the list: nothing can start unnoticed in between. Reports begin once the list has been read.
        _registered = _manager.RegisterSessionNotification(_listener) == 0;
        _registeredDuck = _manager.RegisterDuckNotification(null, _listener) == 0;
        return true;
    }

    public void Close()
    {
        if (_registered) _manager!.UnregisterSessionNotification(_listener);
        if (_registeredDuck) _manager!.UnregisterDuckNotification(_listener);
        _registered = _registeredDuck = false;
        // Also without a manager: a report can still arrive while it is being closed, and must not count for the next output.
        while (_created.TryDequeue(out var c)) Marshal.ReleaseComObject(c);
        if (_manager == null) return;
        Marshal.ReleaseComObject(_manager);
        _manager = null;
        _endpoint = null;
    }

    /// <summary>A session that several processes share has a number too: Windows says so with a success code of its own.</summary>
    internal static uint PidOf(int result, uint pid) => result >= 0 ? pid : 0;

    private static IEnumerable<object> Controls(IAudioSessionManager2 manager)
    {
        if (manager.GetSessionEnumerator(out var list) != 0 || list == null) yield break;
        try
        {
            if (list.GetCount(out var n) != 0) yield break;
            for (int i = 0; i < n; i++) if (list.GetSession(i, out var c) == 0 && c != null) yield return c;
        }
        finally { Marshal.ReleaseComObject(list); }
    }

    public IReadOnlyList<IMixSession> Discover()
    {
        var found = new List<IMixSession>();
        if (_manager == null) return found;
        void Add(object control)
        {
            if (Session.Create(this, control) is { } s) found.Add(s); else Marshal.ReleaseComObject(control);
        }
        // The list may not hold ones that were reported before.
        while (_created.TryDequeue(out var c)) Add(c);
        foreach (var c in Controls(_manager)) Add(c);
        return found;
    }

    public IReadOnlyList<(string Path, string Output)> Elsewhere()
    {
        var found = new List<(string, string)>();
        if (_enum.EnumAudioEndpoints(EDataFlow.Render, CoreAudioNative.DEVICE_STATE_ACTIVE, out var devices) != 0 || devices == null) return found;
        try
        {
            if (devices.GetCount(out var n) != 0) return found;
            for (int i = 0; i < n; i++)
            {
                if (devices.Item(i, out var d) != 0 || d == null) continue;
                try
                {
                    if (d.GetId(out var id) != 0 || id == _endpoint || Manager(d) is not { } manager) continue;
                    try
                    {
                        foreach (var c in Controls(manager))
                        {
                            try
                            {
                                if (c is IAudioSessionControl2 s && s.GetState(out var state) == 0 && state == Active && s.IsSystemSoundsSession() != 0
                                    && PidOf(s.GetProcessId(out var p), p) is var pid and not 0 && MixProcesses.ProgramOf(pid) is { } path)
                                    found.Add((path, CoreAudioNative.FriendlyName(d) ?? "another output"));
                            }
                            finally { Marshal.ReleaseComObject(c); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(manager); }
                }
                finally { Marshal.ReleaseComObject(d); }
            }
        }
        finally { Marshal.ReleaseComObject(devices); }
        return found;
    }

    public (string? Name, ImageSource? Icon) Look(string path) => MixProcesses.Look(path);
    public bool IsUninstalled(string path) => MixProcesses.IsUninstalled(path);

    public void Dispose()
    {
        Close();
        Marshal.ReleaseComObject(_enum);
    }

    /// <summary>What Windows calls. A field of the system keeps it alive for as long as it is registered.</summary>
    private sealed class Listener(WindowsMixSystem owner) : IAudioSessionNotification, IAudioVolumeDuckNotification
    {
        int IAudioSessionNotification.OnSessionCreated(object control)
        {
            try
            {
                owner._created.Enqueue(control);
                owner.Signal?.Invoke(MixSignal.Sessions);
            }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
        int IAudioVolumeDuckNotification.OnVolumeDuckNotification(IntPtr session, int calls)
        {
            try { owner.Signal?.Invoke(MixSignal.Ducking); }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
        int IAudioVolumeDuckNotification.OnVolumeUnduckNotification(IntPtr session)
        {
            try { owner.Signal?.Invoke(MixSignal.Ducking); }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
    }

    private sealed class Session : IMixSession, IAudioSessionEvents
    {
        private readonly WindowsMixSystem _owner;
        private readonly object _object;             // one COM object behind both interfaces
        private readonly IAudioSessionControl2 _control;
        private readonly ISimpleAudioVolume _volume;
        private bool _following, _disposed;
        private volatile bool _ended;
        private string? _path;
        private bool _pathKnown;

        public string InstanceId { get; }
        public string Id { get; }

        private Session(WindowsMixSystem owner, object o, IAudioSessionControl2 control, ISimpleAudioVolume volume, string id, string instance)
        {
            (_owner, _object, _control, _volume, Id, InstanceId) = (owner, o, control, volume, id, instance);
        }

        public static Session? Create(WindowsMixSystem owner, object o) =>
            o is IAudioSessionControl2 control && o is ISimpleAudioVolume volume && control.GetSessionIdentifier(out var id) == 0 && control.GetSessionInstanceIdentifier(out var instance) == 0
                ? new(owner, o, control, volume, id, instance) : null;

        public uint ProcessId => PidOf(_control.GetProcessId(out var pid), pid);
        public bool IsSystemSounds => _control.IsSystemSoundsSession() == 0;
        public string? Path
        {
            get
            {
                if (!_pathKnown) { _path = MixProcesses.ProgramOf(ProcessId); _pathKnown = true; }
                return _path;
            }
        }
        private int State => _ended ? Expired : _control.GetState(out var s) == 0 ? s : Expired;
        public bool IsPlaying => State == Active;
        public bool IsOver => State is var s && (s == Expired || (s != Active && MixProcesses.IsOver(ProcessId)));
        public float? Volume => _volume.GetMasterVolume(out var v) == 0 && float.IsFinite(v) ? v : null;
        public bool IsMuted => _volume.GetMute(out var m) == 0 && m;
        public bool SetVolume(float volume) => float.IsFinite(volume) && _volume.SetMasterVolume(Math.Clamp(volume, 0, 1), ref _context) == 0;
        public void Follow() => _following = _following || _control.RegisterAudioSessionNotification(this) == 0;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_following) _control.UnregisterAudioSessionNotification(this);
            Marshal.ReleaseComObject(_object);
        }

        int IAudioSessionEvents.OnDisplayNameChanged(IntPtr name, IntPtr context) => 0;
        int IAudioSessionEvents.OnIconPathChanged(IntPtr path, IntPtr context) => 0;
        int IAudioSessionEvents.OnChannelVolumeChanged(int count, IntPtr levels, int changed, IntPtr context) => 0;
        int IAudioSessionEvents.OnGroupingParamChanged(IntPtr group, IntPtr context) => 0;
        int IAudioSessionEvents.OnSimpleVolumeChanged(float level, int muted, IntPtr context)
        {
            try { if (context == IntPtr.Zero || Marshal.PtrToStructure<Guid>(context) != _context) _owner.Signal?.Invoke(MixSignal.Levels); }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
        int IAudioSessionEvents.OnStateChanged(int state)
        {
            try { _owner.Signal?.Invoke(MixSignal.Sessions); }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
        int IAudioSessionEvents.OnSessionDisconnected(int reason)
        {
            try
            {
                _ended = true;
                _owner.Signal?.Invoke(reason is 0 or 1 ? MixSignal.Lost : MixSignal.Sessions); // 0 device removed, 1 sound service stopped
            }
            catch (Exception e) { App.Log(e); }
            return 0;
        }
    }
}

/// <summary>Which program a process is. Asks only for what Windows tells everybody, never for access to the process itself.</summary>
internal static class MixProcesses
{
    private const uint QueryLimited = 0x1000;

    /// <summary>The program, or for a web page shown inside another program, that one.</summary>
    public static string? ProgramOf(uint pid)
    {
        if (pid == 0 || Look(pid)?.Path is not { } path) return null;
        if (MixPrograms.KeyOf(path) != MixPrograms.WebView) return path;
        var parents = Parents();
        return MixPrograms.HostOf(pid, p => Look(p) is { } x && parents.TryGetValue(p, out var parent) ? (parent, x.Started, x.Path) : null) ?? path;
    }

    private static (long Started, string? Path)? Look(uint pid)
    {
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var name = new StringBuilder(1024);
            int length = name.Capacity;
            string? path = QueryFullProcessImageName(h, 0, name, ref length) ? name.ToString() : null;
            return (GetProcessTimes(h, out var started, out _, out _, out _) ? started : 0, path);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Windows can keep the sound session of a program that is gone.</summary>
    public static bool IsOver(uint pid)
    {
        if (pid == 0) return false;
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == 87; // no such process; anything else is a refusal
        try { return GetExitCodeProcess(h, out var code) && code != 259; } // still active
        finally { CloseHandle(h); }
    }

    private static Dictionary<uint, uint> Parents()
    {
        var all = new Dictionary<uint, uint>();
        var list = CreateToolhelp32Snapshot(2, 0); // processes
        if (list == new IntPtr(-1)) return all;
        try
        {
            var e = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
            for (bool more = Process32First(list, ref e); more; more = Process32Next(list, ref e)) all[e.Pid] = e.Parent;
        }
        finally { CloseHandle(list); }
        return all;
    }

    public static (string? Name, ImageSource? Icon) Look(string path)
    {
        string? name = null;
        ImageSource? image = null;
        // A path from a session's identifier (\Device\…) can't be opened; the file name has to do.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith('\\')) return (null, null);
        try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon != null)
            {
                image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception or ExternalException) { }
        return (name, image);
    }

    /// <summary>The disk is there and the program isn't. (Not known for paths from a session's identifier.)</summary>
    public static bool IsUninstalled(string path) => Path.IsPathFullyQualified(path) && !path.StartsWith('\\') && Directory.Exists(Path.GetPathRoot(path)) && !File.Exists(path);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public int Size;
        public int Usage;
        public uint Pid;
        public IntPtr Heap;
        public int Module, Threads;
        public uint Parent;
        public int Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int length);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long started, out long ended, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint what, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr list, ref ProcessEntry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr list, ref ProcessEntry e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}

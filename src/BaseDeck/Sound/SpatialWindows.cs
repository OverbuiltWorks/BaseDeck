using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BaseDeck.Sound;

/// <summary>
/// The real <see cref="ISpatialSound"/>: Windows.Media.Audio.SpatialAudioDeviceConfiguration (Windows 10 1809 and later).
/// Called by hand, because the ready-made C# wrapper is about 25 MB, many times the size of this program.
/// Interface ids and the order of the methods are those of windows.media.audio.idl in the Windows SDK.
/// </summary>
/// <param name="statics">For tests: where the configurations come from instead of Windows.</param>
internal sealed class WindowsSpatialSound(Func<ISpatialConfigurationStatics>? statics = null) : ISpatialSound
{
    private const string ClassName = "Windows.Media.Audio.SpatialAudioDeviceConfiguration";
    private const int AccessDenied = unchecked((int)0x80070005);
    /// <summary>How long Windows may take to answer, and then to start using the new format.</summary>
    internal TimeSpan AnswerTime { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan SettleTime { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// This part of Windows wants the device's interface path. With the plain id of the audio device it doesn't fail:
    /// it answers "not supported" and "off", whatever is true.
    /// </summary>
    internal static string DevicePath(string endpointId) => endpointId.StartsWith(@"\\?\", StringComparison.Ordinal) ? endpointId
        : $@"\\?\SWD#MMDEVAPI#{endpointId}#{{e6327cad-dcec-4949-ae8a-991e976a79d2}}";

    internal static string SettingsLink(string? endpointId) =>
        endpointId == null ? "ms-settings:sound" : "ms-settings:sound-properties?endpointId=" + endpointId;

    public SpatialState Read(string endpointId) => With(endpointId, Read);

    private static SpatialState Read(ISpatialConfiguration c)
    {
        Marshal.ThrowExceptionForHR(c.IsSpatialAudioSupported(out byte supported));
        return new(supported != 0, Text(c.DefaultSpatialAudioFormat), Text(c.ActiveSpatialAudioFormat));
    }

    public async Task<SpatialChange> SetAsync(string endpointId, string format)
    {
        try
        {
            // On a pool thread throughout: these objects then never wait for the window's thread.
            var status = await Task.Run(() => SetAndWaitAsync(endpointId, format)).ConfigureAwait(false);
            if (status == 0) return new(true);
            App.Log($"3D sound: Windows answered {status} to {format}.");
            return new(false, status switch
            {
                1 => "Windows doesn't let other apps change this setting on your PC.",
                2 => "Windows says the license for this format has expired.",
                3 => "Windows says this format isn't set up for this headset.",
                4 => "Windows says this headset doesn't support it.",
                Unanswered => "Windows didn't respond.",
                NotKept => "Windows didn't apply the change.",
                _ => "Windows didn't provide a reason.",
            });
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException or NotSupportedException or TypeLoadException or DllNotFoundException or EntryPointNotFoundException)
        {
            App.Log(e);
            return new(false, e.HResult == AccessDenied ? "Windows doesn't let other apps change this setting on your PC." : "Windows reported an error.");
        }
    }

    private const int Unanswered = -1, NotKept = -2;

    /// <summary>0 when it worked, one of Windows' SetDefaultSpatialAudioFormatStatus, or one of the two above.</summary>
    private async Task<int> SetAndWaitAsync(string endpointId, string format)
    {
        // Every change restarts all sound on the device: nothing when it is as wanted already.
        if (Read(endpointId) is var now && now.Chosen == format && now.Active == format) return 0;

        var operation = With(endpointId, c =>
        {
            Marshal.ThrowExceptionForHR(UseText(format, h => (c.SetDefaultSpatialAudioFormatAsync(h, out var o), o), out var started));
            return started ?? throw new COMException("No operation.");
        });
        try
        {
            var info = (IAsyncOperationInfo)operation;
            int state = 0;
            for (var clock = Stopwatch.StartNew(); ; await Task.Delay(50).ConfigureAwait(false))
            {
                Marshal.ThrowExceptionForHR(info.Status(out state));
                if (state != 0) break; // 0 started, 1 done, 2 cancelled, 3 failed
                if (clock.Elapsed > AnswerTime) { info.Cancel(); return Unanswered; }
            }
            if (state != 1)
            {
                info.ErrorCode(out int error);
                Marshal.ThrowExceptionForHR(error);
                return Unanswered;
            }
            Marshal.ThrowExceptionForHR(operation.GetResults(out var result));
            if (result == null) return Unanswered;
            try { Marshal.ThrowExceptionForHR(result.Status(out int status)); if (status != 0) return status; }
            finally { Free(result); }
        }
        finally { Free(operation); }

        for (var clock = Stopwatch.StartNew(); ; await Task.Delay(100).ConfigureAwait(false))
        {
            // The device restarts with the new format, and while it does, Windows may not know it.
            try { now = Read(endpointId); }
            catch (Exception) when (clock.Elapsed < SettleTime) { continue; }
            if (now.Chosen == format && now.Active == format) return 0;
            // Chosen but not in use is no refusal: Windows waits while a program has the device to itself.
            if (clock.Elapsed > SettleTime) return now.Chosen == format ? 0 : NotKept;
        }
    }

    public bool OpenSettings(string? endpointId)
    {
        foreach (var link in endpointId == null ? new[] { SettingsLink(null) } : [SettingsLink(endpointId), SettingsLink(null)])
            try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); return true; }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { App.Log(e); }
        return false;
    }

    private T With<T>(string endpointId, Func<ISpatialConfiguration, T> use)
    {
        var all = statics?.Invoke() ?? Activate<ISpatialConfigurationStatics>(ClassName);
        ISpatialConfiguration? one = null;
        try
        {
            Marshal.ThrowExceptionForHR(UseText(DevicePath(endpointId), h => (all.GetForDeviceId(h, out var c), c), out one));
            return use(one ?? throw new COMException("No configuration."));
        }
        finally { Free(one); Free(all); }
    }

    private static void Free(object? o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

    // Windows Runtime strings and classes.

    internal static T Activate<T>(string className) where T : class
    {
        var iid = typeof(T).GUID;
        Marshal.ThrowExceptionForHR(UseText(className, h => (RoGetActivationFactory(h, ref iid, out var p), p), out IntPtr factory));
        try { return (T)Marshal.GetObjectForIUnknown(factory); }
        finally { Marshal.Release(factory); }
    }

    internal static int UseText<T>(string text, Func<IntPtr, (int, T)> call, out T result)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(text, text.Length, out var h));
        try { (int hr, result) = call(h); return hr; }
        finally { WindowsDeleteString(h); }
    }

    internal delegate int TextGetter(out IntPtr text);

    /// <summary>Read and free a string property.</summary>
    internal static string RawText(TextGetter get)
    {
        Marshal.ThrowExceptionForHR(get(out var h));
        try { return Marshal.PtrToStringUni(WindowsGetStringRawBuffer(h, out int length), length); }
        finally { WindowsDeleteString(h); }
    }

    private static string Text(TextGetter get) => SpatialFormat.Clean(RawText(get));

    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr className, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll")] internal static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, int length, out IntPtr h);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr h);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr h, out int length);
}

// Every Windows Runtime interface starts with the three methods of IInspectable. .NET no longer knows that kind of
// interface, so they are listed here to keep the places of the others; nothing calls them.

[ComImport, Guid("3EC37F7B-936D-4E04-9728-2827D9F758C4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISpatialConfigurationStatics
{
    void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
    [PreserveSig] int GetForDeviceId(IntPtr deviceId, out ISpatialConfiguration? configuration);
}

[ComImport, Guid("EE830034-61CF-5749-9DA4-10F0FE028199"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISpatialConfiguration
{
    void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
    [PreserveSig] int DeviceId(out IntPtr id);
    [PreserveSig] int IsSpatialAudioSupported(out byte supported);
    [PreserveSig] int IsSpatialAudioFormatSupported(IntPtr format, out byte supported);
    [PreserveSig] int ActiveSpatialAudioFormat(out IntPtr format);
    [PreserveSig] int DefaultSpatialAudioFormat(out IntPtr format);
    [PreserveSig] int SetDefaultSpatialAudioFormatAsync(IntPtr format, out ISpatialOperation? operation);
}

/// <summary>IAsyncOperation of SetDefaultSpatialAudioFormatResult.</summary>
[ComImport, Guid("49E3B522-42D9-5909-80F1-33F9DAE69BC1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISpatialOperation
{
    void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
    [PreserveSig] int SetCompleted(IntPtr handler);
    [PreserveSig] int GetCompleted(out IntPtr handler);
    [PreserveSig] int GetResults(out ISpatialResult? result);
}

[ComImport, Guid("1C2AA511-1400-5E70-9EA9-AE151241E8EA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISpatialResult
{
    void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
    [PreserveSig] int Status(out int status);
}

/// <summary>IAsyncInfo.</summary>
[ComImport, Guid("00000036-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAsyncOperationInfo
{
    void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
    [PreserveSig] int Id(out uint id);
    [PreserveSig] int Status(out int status);
    [PreserveSig] int ErrorCode(out int error);
    [PreserveSig] int Cancel();
    [PreserveSig] int Close();
}

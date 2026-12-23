using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static BaseDeck.Hid.HidNative;

namespace BaseDeck.Hid;

/// <param name="Revision">The version number in the device's USB description.</param>
public sealed record HidDeviceInfo(string Path, ushort VendorId, ushort ProductId, ushort UsagePage, ushort Usage,
    int InputLength, int OutputLength, int FeatureLength, int Revision = 0);

/// <summary>One open HID collection. Tests and the demo use an in-memory one instead of real hardware.</summary>
public interface IHidChannel : IDisposable
{
    HidDeviceInfo Info { get; }
    /// <summary>Write an output report; it starts with the report id.</summary>
    Task WriteAsync(byte[] report, CancellationToken ct);
    /// <summary>Send a feature report of exactly <see cref="HidDeviceInfo.FeatureLength"/> bytes, starting with the report id.</summary>
    Task SetFeatureAsync(byte[] report, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Read one input report (report id at index 0). An empty array means the device is gone.</summary>
    Task<byte[]> ReadAsync(CancellationToken ct);
    /// <summary>Read a feature report (report id at index 0), or null when the device doesn't give it.</summary>
    Task<byte[]?> GetFeatureAsync(byte reportId) => Task.FromResult<byte[]?>(null);
}

/// <summary>Minimal Win32 HID access: enumerate, open, write output reports, read input reports.</summary>
public sealed class HidDevice : IHidChannel
{
    private readonly SafeFileHandle _handle;
    private readonly FileStream _stream;
    public HidDeviceInfo Info { get; }

    private HidDevice(HidDeviceInfo info, SafeFileHandle handle, bool readOnly)
    {
        Info = info;
        _handle = handle;
        _stream = new FileStream(handle, readOnly ? FileAccess.Read : FileAccess.ReadWrite, 0, isAsync: true);
    }

    /// <summary>
    /// Every collection of a vendor, or only those of some product ids. Devices that must be left alone (updating, on a charging
    /// cable) are never in it, and never touched.
    /// </summary>
    public static List<HidDeviceInfo> Enumerate(ushort vendorId, ushort[]? only = null) => Device.Models.HeadsetIds.Enumerate(new WindowsHid(), vendorId, only);

    /// <summary>The device paths of a vendor. Asks only Windows' own list: no device is opened.</summary>
    public static List<string> Paths(ushort vendorId)
    {
        var result = new List<string>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                var path = GetPath(set, ref data);
                if (path != null && path.Contains($"vid_{vendorId:x4}", StringComparison.OrdinalIgnoreCase)) result.Add(path);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    private static string? GetPath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data)
    {
        SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
        if (size <= 0) return null;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
            if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, buf, size, out _, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(buf + 4);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static HidDeviceInfo? Query(string path)
    {
        // Zero access rights: lets us read attributes/caps even while another app has the device open.
        using var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        return h.IsInvalid ? null : Describe(h, path);
    }

    private static HidDeviceInfo? Describe(SafeFileHandle h, string path)
    {
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(h, ref attr)) return null;
        if (!HidD_GetPreparsedData(h, out var pp)) return null;
        try
        {
            if (HidP_GetCaps(pp, out var caps) != HIDP_STATUS_SUCCESS) return null;
            return new HidDeviceInfo(path, attr.VendorID, attr.ProductID, caps.UsagePage, caps.Usage,
                caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength, attr.VersionNumber);
        }
        finally { HidD_FreePreparsedData(pp); }
    }

    public static HidDevice Open(HidDeviceInfo info, bool readOnly = false)
    {
        var h = CreateFileW(info.Path, readOnly ? GENERIC_READ : GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new Win32Exception(error);
        }
        return new HidDevice(info, h, readOnly);
    }

    /// <summary>Write an output report. <paramref name="report"/> starts with the report id; padded to the report length.</summary>
    public async Task WriteAsync(byte[] report, CancellationToken ct)
    {
        var buf = new byte[Info.OutputLength];
        Array.Copy(report, buf, Math.Min(report.Length, buf.Length));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1000);
        await _stream.WriteAsync(buf, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Send a feature report, after asking the handle it goes through that this is still the device that was opened.
    /// Refused: IOException. No answer within a second: TimeoutException, and no point in trying again.
    /// </summary>
    public async Task SetFeatureAsync(byte[] report, CancellationToken ct)
    {
        // Windows' call only comes back when it is done, and has no time limit of its own. It needs a handle that isn't
        // overlapped: on the one used for reading, an input report arriving meanwhile would end the wait too early, with
        // the report still on its way and its memory already free for something else.
        var send = Task.Run(() =>
        {
            using var h = CreateFileW(Info.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException($"Windows couldn't open the device for the report (error {Marshal.GetLastWin32Error()}).");
            if (report.Length != Info.FeatureLength || Describe(h, Info.Path) != Info) throw new IOException("This isn't the device that was opened.");
            if (!HidD_SetFeature(h, report, report.Length)) throw new IOException($"Windows couldn't send the report (error {Marshal.GetLastWin32Error()}).");
        }, ct);
        await send.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
    }

    /// <summary>Read one input report (report id at index 0).</summary>
    public async Task<byte[]> ReadAsync(CancellationToken ct)
    {
        var buf = new byte[Info.InputLength];
        int n = await _stream.ReadAsync(buf, ct).ConfigureAwait(false);
        return n == buf.Length ? buf : buf[..n];
    }

    /// <summary>
    /// On a handle of its own: this call can't be cancelled, and Windows would make it wait for the pending read on the other one.
    /// </summary>
    public async Task<byte[]?> GetFeatureAsync(byte reportId)
    {
        if (Info.FeatureLength < 2) return null;
        var call = Task.Run(() =>
        {
            using var h = CreateFileW(Info.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            var buf = new byte[Info.FeatureLength];
            buf[0] = reportId;
            return !h.IsInvalid && HidD_GetFeature(h, buf, buf.Length) ? buf : null;
        });
        return await Task.WhenAny(call, Task.Delay(1000)).ConfigureAwait(false) == call ? await call.ConfigureAwait(false) : null;
    }

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { }
        _handle.Dispose();
    }
}

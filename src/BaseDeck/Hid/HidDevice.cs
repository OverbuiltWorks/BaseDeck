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
    /// <summary>Read a feature report with cancellation support.</summary>
    Task<byte[]?> GetFeatureAsync(byte reportId, CancellationToken ct) => GetFeatureAsync(reportId);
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

    private static readonly TimeSpan FeatureTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Send a feature report, after asking the handle it goes through that this is still the device that was opened.
    /// Refused: IOException. No answer within a second: TimeoutException, and no point in trying again.
    /// </summary>
    public async Task SetFeatureAsync(byte[] report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (report.Length != Info.FeatureLength) throw new IOException("This isn't the device that was opened.");
        // A dedicated overlapped handle lets DeviceIoControl cancel cleanly via CancelIoEx on timeout or unplug,
        // without blocking a ThreadPool thread or colliding with pending input reads on _handle.
        using var h = CreateFileW(Info.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException($"Windows couldn't open the device for the report (error {Marshal.GetLastWin32Error()}).");
        var deadline = Environment.TickCount64 + (long)FeatureTimeout.TotalMilliseconds;
        var current = await DescribeOverlappedAsync(h, Info.Path, Remaining(deadline), ct).ConfigureAwait(false);
        if (current != Info) throw new IOException("This isn't the device that was opened.");
        int err = await DeviceIoControlAsync(h, IOCTL_HID_SET_FEATURE, inBuffer: report, outBuffer: null, Remaining(deadline), ct).ConfigureAwait(false);
        if (err != 0) throw new IOException($"Windows couldn't send the report (error {err}).");
    }

    /// <summary>Read one input report (report id at index 0).</summary>
    public async Task<byte[]> ReadAsync(CancellationToken ct)
    {
        var buf = new byte[Info.InputLength];
        int n = await _stream.ReadAsync(buf, ct).ConfigureAwait(false);
        return n == buf.Length ? buf : buf[..n];
    }

    public Task<byte[]?> GetFeatureAsync(byte reportId) => GetFeatureAsync(reportId, CancellationToken.None);

    /// <summary>
    /// On a dedicated overlapped handle so a hung USB transfer cancels cleanly via CancelIoEx instead of wedging a thread or colliding with pending reads.
    /// </summary>
    public async Task<byte[]?> GetFeatureAsync(byte reportId, CancellationToken ct)
    {
        if (Info.FeatureLength < 2) return null;
        ct.ThrowIfCancellationRequested();
        using var h = CreateFileW(Info.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var buf = new byte[Info.FeatureLength];
        buf[0] = reportId;
        try
        {
            int err = await DeviceIoControlAsync(h, IOCTL_HID_GET_FEATURE, inBuffer: null, outBuffer: buf, FeatureTimeout, ct).ConfigureAwait(false);
            return err == 0 ? buf : null;
        }
        catch (TimeoutException) { return null; }
    }

    private static TimeSpan Remaining(long deadlineTick)
    {
        long left = deadlineTick - Environment.TickCount64;
        if (left <= 0) throw new TimeoutException("The device didn't answer in time.");
        return TimeSpan.FromMilliseconds(left);
    }

    private static async Task<HidDeviceInfo?> DescribeOverlappedAsync(SafeFileHandle h, string path, TimeSpan timeout, CancellationToken ct)
    {
        var infoBuf = new byte[Marshal.SizeOf<HID_COLLECTION_INFORMATION>()];
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        int err = await DeviceIoControlAsync(h, IOCTL_HID_GET_COLLECTION_INFORMATION, null, infoBuf, Remaining(deadline), ct).ConfigureAwait(false);
        if (err != 0) return null;
        var col = MemoryMarshal.Read<HID_COLLECTION_INFORMATION>(infoBuf);
        if (col.DescriptorSize == 0 || col.DescriptorSize > 1 << 20) return null;
        var descBuf = new byte[col.DescriptorSize];
        err = await DeviceIoControlAsync(h, IOCTL_HID_GET_COLLECTION_DESCRIPTOR, null, descBuf, Remaining(deadline), ct).ConfigureAwait(false);
        if (err != 0) return null;
        var pin = GCHandle.Alloc(descBuf, GCHandleType.Pinned);
        try
        {
            if (HidP_GetCaps(pin.AddrOfPinnedObject(), out var caps) != HIDP_STATUS_SUCCESS) return null;
            return new HidDeviceInfo(path, col.VendorID, col.ProductID, caps.UsagePage, caps.Usage,
                caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength, col.VersionNumber);
        }
        finally { pin.Free(); }
    }

    private static Task<int> DeviceIoControlAsync(SafeFileHandle h, uint ioctl, byte[]? inBuffer, byte[]? outBuffer, TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = new ManualResetEvent(false);
        var inPin = inBuffer != null ? GCHandle.Alloc(inBuffer, GCHandleType.Pinned) : default;
        var outPin = outBuffer != null ? GCHandle.Alloc(outBuffer, GCHandleType.Pinned) : default;
        int ovSize = Marshal.SizeOf<NativeOverlapped>();
        var ovPtr = Marshal.AllocHGlobal(ovSize);
        bool addedRef = false;
        try
        {
            unsafe { new Span<byte>((void*)ovPtr, ovSize).Clear(); }
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() }, ovPtr, false);
            h.DangerousAddRef(ref addedRef);
        }
        catch
        {
            if (addedRef) h.DangerousRelease();
            Marshal.FreeHGlobal(ovPtr);
            if (inPin.IsAllocated) inPin.Free();
            if (outPin.IsAllocated) outPin.Free();
            evt.Dispose();
            throw;
        }

        void Release()
        {
            if (addedRef) { addedRef = false; h.DangerousRelease(); }
            Marshal.FreeHGlobal(ovPtr);
            if (inPin.IsAllocated) inPin.Free();
            if (outPin.IsAllocated) outPin.Free();
        }

        return RunOverlappedAsync(
            start: () =>
            {
                IntPtr inPtr = inPin.IsAllocated ? inPin.AddrOfPinnedObject() : IntPtr.Zero;
                IntPtr outPtr = outPin.IsAllocated ? outPin.AddrOfPinnedObject() : IntPtr.Zero;
                bool ok = DeviceIoControl(h, ioctl, inPtr, inBuffer?.Length ?? 0, outPtr, outBuffer?.Length ?? 0, out _, ovPtr);
                return ok ? (true, 0) : (false, Marshal.GetLastWin32Error());
            },
            cancel: () => CancelIoEx(h, ovPtr),
            getResult: () => GetOverlappedResult(h, ovPtr, out _, bWait: false) ? (true, 0) : (false, Marshal.GetLastWin32Error()),
            release: Release,
            evt: evt,
            timeout: timeout,
            ct: ct);
    }

    /// <summary>
    /// Drives a single Win32 overlapped operation asynchronously with timeout, cancellation, CancelIoEx, and
    /// completion-gated resource cleanup so pinned buffers, OVERLAPPED memory, and handles stay valid until the kernel finishes.
    /// </summary>
    internal static async Task<int> RunOverlappedAsync(
        Func<(bool Completed, int Error)> start,
        Action cancel,
        Func<(bool Ok, int Error)> getResult,
        Action release,
        ManualResetEvent evt,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var (completedSync, startErr) = start();
        if (completedSync || startErr != ERROR_IO_PENDING)
        {
            try { release(); }
            finally { evt.Dispose(); }
            return completedSync ? 0 : startErr;
        }

        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        bool done = false;
        bool canceled = false;
        RegisteredWaitHandle? waitReg = null;

        lock (gate)
        {
            waitReg = ThreadPool.RegisterWaitForSingleObject(evt, (_, _) =>
            {
                int result;
                RegisteredWaitHandle? reg;
                lock (gate)
                {
                    if (done) return;
                    done = true;
                    var (ok, ioErr) = getResult();
                    result = ok ? 0 : ioErr;
                    reg = waitReg;
                    waitReg = null;
                    release();
                }
                reg?.Unregister(null);
                evt.Dispose();
                tcs.TrySetResult(result);
            }, null, Timeout.Infinite, executeOnlyOnce: true);
        }

        void Abort(bool fromToken)
        {
            lock (gate)
            {
                if (done || canceled) return;
                canceled = true;
                cancel();
            }
            if (fromToken) tcs.TrySetCanceled(ct);
            else tcs.TrySetException(new TimeoutException("The device didn't answer in time."));
        }

        using var timer = new Timer(_ => Abort(fromToken: false), null, timeout, Timeout.InfiniteTimeSpan);
        using var ctReg = ct.Register(() => Abort(fromToken: true));
        return await tcs.Task.ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { }
        _handle.Dispose();
    }
}

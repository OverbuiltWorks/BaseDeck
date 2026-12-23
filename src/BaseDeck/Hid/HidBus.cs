namespace BaseDeck.Hid;

/// <summary>What is plugged in. The demo and the tests have a simulated one.</summary>
internal interface IHidBus
{
    /// <summary>Windows' names for every HID collection of this vendor. Opens nothing.</summary>
    IReadOnlyList<string> Paths(ushort vendorId);
    /// <summary>Usage page and report lengths. Windows opens the device for this, without the right to read or write.</summary>
    HidDeviceInfo? Query(string path);
    IHidChannel Open(HidDeviceInfo info, bool readOnly);
}

internal sealed class WindowsHid : IHidBus
{
    public IReadOnlyList<string> Paths(ushort vendorId) => HidDevice.Paths(vendorId);
    public HidDeviceInfo? Query(string path) => HidDevice.Query(path);
    public IHidChannel Open(HidDeviceInfo info, bool readOnly) => HidDevice.Open(info, readOnly);
}

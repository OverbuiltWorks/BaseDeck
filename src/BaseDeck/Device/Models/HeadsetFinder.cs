using System.ComponentModel;
using BaseDeck.Hid;

namespace BaseDeck.Device.Models;

/// <summary>What is plugged in, as far as the product ids tell.</summary>
/// <param name="Station">A Nova Pro Wireless base station, which comes before everything here.</param>
/// <param name="Models">Headsets that can be read, the preferred one first.</param>
/// <param name="LeftAlone">Devices that aren't touched, the one worth talking about first.</param>
internal sealed record PluggedIn(bool Station, IReadOnlyList<HeadsetModel> Models, IReadOnlyList<HandsOff> LeftAlone)
{
    public static readonly PluggedIn Nothing = new(false, [], []);
}

/// <summary>Finds and opens the headsets other than the Nova Pro Wireless. Looking around opens nothing.</summary>
internal sealed class HeadsetFinder(IHidBus bus)
{
    public PluggedIn Look()
    {
        var ids = bus.Paths(NovaProDevice.VendorId).Select(HeadsetIds.FromPath).OfType<ushort>().ToHashSet();
        return new(NovaProDevice.ProductIds.Any(ids.Contains), HeadsetModels.All.Where(m => ids.Contains(m.Id)).ToList(),
            ids.Where(HeadsetIds.LeftAlone.ContainsKey).Select(id => HeadsetIds.LeftAlone[id]).Distinct()
               .OrderBy(w => w switch { HandsOff.WrongPortElite or HandsOff.WrongPortOmni => 0, HandsOff.Bootloader => 1, HandsOff.Cable => 2, _ => 3 }).ToList());
    }

    /// <summary>Open one of the models found. Null when it has gone since.</summary>
    /// <param name="toWrite">Its owner wants to change something: also open one that has nothing to tell.</param>
    /// <exception cref="StationUnavailableException">It is there but can't be used; the message is for the user.</exception>
    public ReadOnlyHeadset? Open(HeadsetModel model, bool toWrite = false)
    {
        var f = model.Family;
        var paths = bus.Paths(NovaProDevice.VendorId).Where(p => HeadsetIds.MayTouch(p) && HeadsetIds.FromPath(p) == model.Id).ToList();
        if (paths.Count == 0) return null;
        if (f.Queries.Length == 0 && !toWrite) return new(model, null, null); // nothing to ask, so nothing to open

        List<HidDeviceInfo> At(string? usbInterface) => usbInterface == null ? [] :
            paths.Where(p => p.Contains("&" + usbInterface, StringComparison.OrdinalIgnoreCase)).Select(bus.Query).OfType<HidDeviceInfo>().ToList();
        // Exact lengths: they also tell whether the device numbers its reports, and a question in the wrong form is another command.
        var control = At(f.Interface).Where(d => d.UsagePage == 0xFFC0 && d.ProductId == model.Id).ToList();
        var cmdInfo = control.FirstOrDefault(d => d.OutputLength == f.Length && d.InputLength == f.Length)
            ?? throw new StationUnavailableException(control.Count > 0
                ? $"This {model.Name} doesn't match the layout BaseDeck expects, so nothing was queried. Please copy a test report and open an issue on GitHub to help us fix this."
                : $"The {f.Plug} is plugged in, but its control interface isn't available. Unplug it, wait a few seconds, and plug it back in.");
        var evInfo = At(f.EventInterface).FirstOrDefault(d => d.UsagePage == 0xFF00 && d.ProductId == model.Id && d.InputLength > 0);
        IHidChannel cmd;
        try { cmd = bus.Open(cmdInfo, readOnly: false); }
        catch (Win32Exception e)
        {
            throw new StationUnavailableException(e.NativeErrorCode is 5 or 32
                ? $"Another app has exclusive access to the {f.Plug}. Close SteelSeries GG or other headset tools; BaseDeck will keep retrying."
                : $"Windows couldn't open the {f.Plug} (error {e.NativeErrorCode}). Unplug it and plug it back in.", e);
        }
        IHidChannel? events = null;
        if (evInfo != null) { try { events = bus.Open(evInfo, readOnly: true); } catch (Win32Exception e) { App.Log(e); } }
        return new(model, cmd, events);
    }

    /// <summary>How a model presents itself to Windows, for a test report. Nothing is sent to it, and it isn't opened for reading either.</summary>
    public List<string> Parts(HeadsetModel model) => bus.Paths(NovaProDevice.VendorId).Where(p => HeadsetIds.MayTouch(p) && HeadsetIds.FromPath(p) == model.Id).Select(p =>
    {
        int i = p.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        string part = i >= 0 && i + 6 <= p.Length ? p.Substring(i + 1, 5).ToLowerInvariant() : "one part";
        return bus.Query(p) is { } d ? $"{part}, page {d.UsagePage:X4}/{d.Usage:X2}, lengths {d.InputLength}/{d.OutputLength}/{d.FeatureLength}" : $"{part}, not readable";
    }).Order(StringComparer.Ordinal).ToList();
}

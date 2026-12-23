using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Device.Models;

namespace BaseDeck;

/// <summary>`BaseDeck.exe --probe [file]`: read-only diagnostics. Sends only queries, changes nothing.</summary>
internal static class Probe
{
    public static async Task<string> RunAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"BaseDeck probe  {DateTime.Now:s}");
        sb.AppendLine("== HID collections (VID 1038) ==");
        foreach (var d in Hid.HidDevice.Enumerate(NovaProDevice.VendorId))
            sb.AppendLine($"PID {d.ProductId:X4} page {d.UsagePage:X4}/{d.Usage:X2} in {d.InputLength} out {d.OutputLength} feat {d.FeatureLength}  {d.Path}");

        foreach (var id in Hid.HidDevice.Paths(NovaProDevice.VendorId).Select(HeadsetIds.FromPath).OfType<ushort>().Distinct())
            if (HeadsetIds.LeftAlone.TryGetValue(id, out var why)) sb.AppendLine($"PID {id:X4} left alone ({why})");

        try
        {
            using var dev = NovaProDevice.TryOpen();
            if (dev == null) sb.AppendLine("Base station command interface: NOT FOUND");
            else
            {
                sb.AppendLine($"Opened base station PID {dev.ProductId:X4}");
                foreach (byte op in new byte[] { StationProtocol.Status, StationProtocol.Station, StationProtocol.SonarFlag, StationProtocol.FirmwareVersion })
                {
                    var r = await dev.QueryAsync(op).ConfigureAwait(false);
                    sb.AppendLine($"query {op:X2}: " + (r == null ? "no reply" : Convert.ToHexString(r.AsSpan(0, Math.Min(r.Length, 40)))));
                }
                var s = await dev.ReadStateAsync().ConfigureAwait(false);
                sb.AppendLine($"state: online={s.HeadsetOnline} batt={s.HeadsetBattery} spare={s.SpareBattery} anc={s.Noise} tr={s.TransparencyLevel} gain={s.Gain} eq={s.EqPreset} " +
                              $"custom=[{string.Join(",", s.CustomEq ?? [])}] mic={s.MicVolume} sidetone={s.Sidetone} led={s.MicLed} autooff={s.AutoOff} vol={s.StationVolume} sonarFlag={s.SonarModeOn} fw={s.Firmware}");
            }
        }
        catch (Exception ex) { sb.AppendLine("HID probe failed: " + ex.Message); }

        sb.AppendLine("== Windows audio endpoint ==");
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                string? defId = null;
                if (en.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var def) == 0 && def != null)
                {
                    try { if (def.GetId(out var id) == 0) defId = id; }
                    finally { Marshal.ReleaseComObject(def); }
                }

                int hr = en.EnumAudioEndpoints(EDataFlow.Render, CoreAudioNative.DEVICE_STATE_ACTIVE, out var coll);
                if (hr != 0 || coll == null)
                {
                    sb.AppendLine($"EnumAudioEndpoints failed: 0x{hr:X8}");
                }
                else
                {
                    try
                    {
                        if (coll.GetCount(out var n) != 0) n = 0;
                        for (int i = 0; i < n; i++)
                        {
                            if (coll.Item(i, out var d) != 0 || d == null) continue;
                            try
                            {
                                string? id = d.GetId(out var rawId) == 0 ? rawId : null;
                                var name = CoreAudioNative.FriendlyName(d) ?? "(unknown)";
                                string mark = id != null && id == defId ? "*" : " ";
                                var iid = CoreAudioNative.IID_IAudioEndpointVolume;
                                int ahr = d.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var o);
                                if (ahr != 0 || o == null)
                                {
                                    sb.AppendLine($"{mark} {name}: Activate failed (0x{ahr:X8})");
                                    continue;
                                }
                                try
                                {
                                    var v = (IAudioEndpointVolume)o;
                                    bool hasRange = v.GetVolumeRange(out var mn, out var mx, out var inc) == 0;
                                    bool hasHw = v.QueryHardwareSupport(out var hw) == 0;
                                    bool hasScalar = v.GetMasterVolumeLevelScalar(out var sc) == 0;
                                    if (hasRange && hasHw && hasScalar)
                                        sb.AppendLine($"{mark} {name}: range {mn:0.##}..{mx:0.##} dB step {inc:0.##}, hw 0x{hw:X}, scalar {sc:0.00}");
                                    else
                                        sb.AppendLine($"{mark} {name}: range={(hasRange ? $"{mn:0.##}..{mx:0.##} dB step {inc:0.##}" : "err")}, hw={(hasHw ? $"0x{hw:X}" : "err")}, scalar={(hasScalar ? $"{sc:0.00}" : "err")}");
                                }
                                finally { Marshal.ReleaseComObject(o); }
                            }
                            finally { Marshal.ReleaseComObject(d); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(coll); }
                }
            }
            finally { Marshal.ReleaseComObject(en); }
        }
        catch (Exception ex) { sb.AppendLine("audio probe failed: " + ex.Message); }
        return sb.ToString();
    }
}

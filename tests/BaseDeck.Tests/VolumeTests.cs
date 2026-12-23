using System.Collections.Concurrent;
using BaseDeck.Audio;
using BaseDeck.Device;

namespace BaseDeck.Tests;

internal static class VolumeTests
{
    internal sealed class FakeInput : IVolumeInput
    {
        public Func<bool> Active { get; set; } = () => false;
        public event Action<int>? Stepped;
        public event Action<int, bool>? SliderMoved;
        public int Pokes;
        public void Poke() => Pokes++;
        public void Key(int notches) { if (Active()) Stepped?.Invoke(notches * VolumeBridge.KeyStep); }
        public void ActiveChanged() { }
        public void Slider(int percent, bool trusted) => SliderMoved?.Invoke(percent, trusted);
        public void Dispose() { }
    }

    private sealed class Rig : IDisposable
    {
        public readonly SimulatedAudio Audio = new();
        public readonly FakeInput Input = new();
        public readonly ConcurrentQueue<int> Sent = new();
        public readonly List<int> Shown = new();
        public bool Fail;
        public readonly VolumeBridge Bridge;
        public Rig(bool holds = false, bool enabled = true)
        {
            Audio.Output!.Holds = holds;
            Bridge = new VolumeBridge(raw => { if (Fail) throw new System.IO.IOException("gone"); Sent.Enqueue(raw); return Task.CompletedTask; }, Audio, Input, null, a => a());
            Bridge.ShowLevel += Shown.Add;
            Bridge.SetEnabled(enabled);
        }
        public Task SentIs(int raw) => Check.Eventually(() => Sent.LastOrDefault(-1) == raw, $"volume {raw} sent (last {Sent.LastOrDefault(-1)})");
        public void Dispose() => Bridge.Dispose();
    }

    [Test] static void PercentAndHardwareStepsMapBothWays()
    {
        Check.Equal(100, VolumeBridge.RawToPercent(0)); Check.Equal(0, VolumeBridge.RawToPercent(56));
        Check.Equal(0, VolumeBridge.PercentToRaw(100)); Check.Equal(56, VolumeBridge.PercentToRaw(0));
        for (int raw = 0; raw <= 56; raw++) Check.Equal(raw, VolumeBridge.PercentToRaw(VolumeBridge.RawToPercent(raw)), $"raw {raw}");
        for (int p = 0; p <= 100; p++) Check.Near(p, VolumeBridge.RawToPercent(VolumeBridge.PercentToRaw(p)), 1, $"{p} %");
        for (int p = 1; p <= 100; p++) Check.True(VolumeBridge.PercentToRaw(p) <= VolumeBridge.PercentToRaw(p - 1), "louder never gets quieter");
        Check.Equal(56, VolumeBridge.PercentToRaw(int.MinValue)); Check.Equal(0, VolumeBridge.PercentToRaw(int.MaxValue));
    }

    [Test] static void MicPercentSplitsIntoHeadsetStepAndWindowsLevel()
    {
        for (int p = 1; p <= 100; p++)
        {
            int step = MicLevel.HardwareStep(p);
            Check.True(step is >= 1 and <= 10, "step in range");
            Check.True(MicLevel.Trim(p) is > 0 and <= 1, "Windows level in range");
            Check.Equal(p, MicLevel.Combine(step, MicLevel.Trim(p)), "combined");
        }
    }

    [Test] static async Task NothingIsSentBeforeTheRealVolumeIsKnown()
    {
        using var r = new Rig();
        r.Input.Key(+1); r.Input.Slider(100, true); r.Bridge.SetPercent(100);
        r.Bridge.OnPipeCommand(new PipeCommand.SetVolume(100), _ => { });
        r.Bridge.OnPipeCommand(new PipeCommand.StepVolume(50), _ => { });
        await Task.Delay(100);
        Check.True(r.Sent.IsEmpty, "nothing sent");
        Check.True(!r.Input.Active(), "volume keys are left to Windows");
        r.Bridge.OnHardwareVolume(40);
        Check.True(r.Sent.IsEmpty, "reading the volume doesn't write it");
        r.Input.Key(+1);
        await r.SentIs(38);
    }

    [Test] static async Task KeysStopWhenTheStationGoesAndStartFromTheNewVolumeWhenItReturns()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(10);
        r.Bridge.OnHardwareGone();
        Check.True(!r.Input.Active(), "keys released");
        r.Bridge.SetPercent(100);
        await Task.Delay(50);
        Check.True(r.Sent.IsEmpty, "nothing sent while it is away");
        r.Bridge.OnHardwareVolume(50); // turned down meanwhile
        r.Input.Key(+1);
        await r.SentIs(48);
    }

    [Test] static void ASliderThatSnappedBackIsReadFromThePointer()
    {
        var slider = new System.Windows.Rect(100, 50, 200, 20);
        System.Windows.Point At(double x) => new(x, 60);
        Check.True(SliderCapture.Over(slider, At(160)) && !SliderCapture.Over(slider, new(160, slider.Bottom + 60)), "on it, or somewhere else");
        Check.Equal(31, SliderCapture.Plausible(31, slider, At(160)), "slider and pointer agree");
        Check.Equal(30, SliderCapture.Plausible(100, slider, At(160)), "snapped back to 100 %");
        Check.Equal(100, SliderCapture.Plausible(100, slider, At(299)), "really at the top");
        Check.Equal(20, SliderCapture.Plausible(20, slider, At(290)), "never more than the slider says");
        Check.Equal(25, SliderCapture.Plausible(100, new(0, 0, 20, 200), new(10, 150)), "vertical");
        Check.Equal(92, SliderCapture.Plausible(100, slider, At(284)), "snapped back, pointer near the top");
        Check.Equal(80, SliderCapture.Plausible(80, slider, At(140), mirrored: true), "right to left");
        Check.Equal(20, SliderCapture.Plausible(100, slider, At(260), mirrored: true), "right to left, snapped back");
    }

    [Test] static async Task ASliderThatStandsStillDoesNotRaiseTheVolumeStepByStep()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(VolumeBridge.PercentToRaw(20));
        int start = r.Bridge.Percent;
        for (int i = 0; i < 20; i++) r.Input.Slider(95, false); // a video's seek bar, and a program that answers every change
        Check.Near(start + 10, r.Bridge.Percent, 1, "one careful step at most");
        await Task.Delay(50);
        r.Input.Slider(10, false);
        Check.Near(10, r.Bridge.Percent, 1, "down at once");
    }

    [Test] static async Task AFailedStepDownDoesNotUnmute()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(20);
        r.Bridge.ToggleMute();
        r.Fail = true;
        r.Input.Key(-1);
        // The headset still has the old volume, and says so at every poll.
        await Check.Eventually(() => { r.Bridge.OnHardwareVolume(20); return r.Bridge.Percent == VolumeBridge.RawToPercent(20); }, "shows what the headset has");
        Check.True(r.Bridge.IsMuted, "still muted");
        r.Bridge.OnHardwareVolume(18);
        Check.True(!r.Bridge.IsMuted, "the knob does unmute");
    }

    [Test] static async Task TurningItDownDoesNotUnmute()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(20);
        r.Bridge.ToggleMute();
        r.Bridge.SetPercent(30);
        await r.SentIs(VolumeBridge.PercentToRaw(30));
        Check.True(r.Bridge.IsMuted, "still muted");
        r.Bridge.SetPercent(40);
        Check.True(!r.Bridge.IsMuted, "turning it up unmutes");
    }

    [Test] static async Task AVolumeMeantForAnotherDeviceIsIgnored()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(40);
        r.Bridge.OnPipeCommand(PipeCommand.Parse("""{"type":"set","percent":90,"endpointId":"speakers"}"""u8)!, _ => { });
        await Task.Delay(60);
        Check.True(r.Sent.IsEmpty, "ignored");
        Check.True(PipeCommand.Parse("""{"type":"set","percent":90,"endpointId":5}"""u8) == null, "a damaged endpointId isn't overlooked");
        r.Bridge.OnPipeCommand(PipeCommand.Parse("""{"type":"set","percent":50,"endpointId":"sim-out"}"""u8)!, _ => { });
        await r.SentIs(28);
    }

    [Test] static void KeysAreLeftAloneWhenAnotherDevicePlays()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(20);
        Check.True(r.Input.Active(), "headset is the default output");
        r.Audio.SetDefault("speakers");
        Check.True(!r.Input.Active(), "speakers are");
        r.Input.Slider(90, true);
        Check.Equal(VolumeBridge.RawToPercent(20), r.Bridge.Percent, "a slider for the speakers doesn't touch the headset");
        r.Audio.SetDefault("sim-out");
        Check.True(r.Input.Active(), "back again");
    }

    [Test] static async Task AnUnknownSliderCanOnlyRaiseTheVolumeALittle()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(VolumeBridge.PercentToRaw(20));
        r.Input.Slider(100, false); // e.g. a video's seek bar under the pointer
        Check.True(r.Bridge.Percent <= 31, $"at most 10 points up, got {r.Bridge.Percent}");
        r.Input.Slider(5, false);
        Check.Near(5, r.Bridge.Percent, 1, "down is always fine");
        r.Input.Slider(80, true); // Windows' own slider
        Check.Near(80, r.Bridge.Percent, 1, "a real volume slider is followed");
        await r.SentIs(VolumeBridge.PercentToRaw(80));
    }

    [Test] static void MuteIsLeftAloneOnReconnectAndLiftedWhenTheKnobGoesUp()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(40);
        r.Bridge.ToggleMute();
        r.Bridge.OnHardwareGone();
        r.Bridge.OnHardwareVolume(20); // reconnected, louder than before
        Check.True(r.Bridge.IsMuted, "still muted after reconnecting");
        r.Bridge.OnHardwareVolume(24);
        Check.True(r.Bridge.IsMuted, "still muted after turning down");
        r.Bridge.OnHardwareVolume(18);
        Check.True(!r.Bridge.IsMuted, "turning the knob up unmutes");
    }

    [Test] static async Task NoFeedbackLoopWhenWindowsHoldsTheSlider()
    {
        using var r = new Rig(holds: true);
        Check.Equal(BridgeMode.Mirror, r.Bridge.Mode);
        r.Bridge.OnHardwareVolume(28);
        Check.Near(0.5, r.Audio.Output!.Level!.Value, 0.01, "Windows' slider follows the knob");
        r.Audio.Output.Change(false, 1f); // Windows restores 100% just after the device appeared
        await Task.Delay(100);
        Check.True(r.Sent.IsEmpty, "a restored level is not a request");
        Check.Near(0.5, r.Audio.Output.Level!.Value, 0.01, "and it is put right");
        await Task.Delay(1000);
        r.Audio.Output.Change(false, 0.75f);
        await r.SentIs(14);
        await Task.Delay(100);
        Check.Equal(1, r.Sent.Count, "one change, one write");
    }

    [Test] static async Task AStaleReadingDoesNotUndoAChange()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(30);
        r.Input.Key(-1);
        r.Bridge.OnHardwareVolume(30); // read before the write reached the station
        Check.Equal(VolumeBridge.RawToPercent(32), r.Bridge.Percent);
        await r.SentIs(32);
    }

    [Test] static async Task AFailedWriteIsCorrectedByTheNextReading()
    {
        using var r = new Rig { Fail = true };
        r.Bridge.OnHardwareVolume(30);
        r.Bridge.SetPercent(100);
        await Task.Delay(100);
        r.Bridge.OnHardwareVolume(30);
        Check.Equal(VolumeBridge.RawToPercent(30), r.Bridge.Percent, "shows what the headset really has");
    }

    [Test] static async Task NativeAndDisabledEndpointsAreNotTouched()
    {
        using var native = new Rig(enabled: false);
        native.Audio.Output!.Range = (-60, 0);
        native.Bridge.SetEnabled(true);
        Check.Equal(BridgeMode.Native, native.Bridge.Mode);
        native.Bridge.OnHardwareVolume(20);
        Check.True(!native.Input.Active(), "Windows does it itself");
        using var off = new Rig(enabled: false);
        off.Bridge.OnHardwareVolume(20);
        Check.True(!off.Input.Active(), "switched off");
        off.Bridge.SetPercent(50); // the app's own slider still works
        await off.SentIs(28);
    }

    [Test] static async Task ABurstOfDeviceChangesEndsInOneRefresh()
    {
        using var r = new Rig();
        r.Bridge.OnHardwareVolume(20);
        int states = 0;
        r.Bridge.StateChanged += () => states++;
        r.Audio.Output = null;
        for (int i = 0; i < 50; i++) r.Audio.RaiseDevicesChanged();
        await Check.Eventually(() => r.Bridge.Mode == BridgeMode.Inactive, "noticed that the endpoint went");
        await Task.Delay(400);
        Check.Equal(1, states, "refreshes");
        Check.True(!r.Input.Active(), "keys released");
    }

    [Test] static void EndpointsAreRecognisedByUsbIdNotByName()
    {
        Check.True(WindowsAudio.IsHeadset(@"{1}.USB\VID_1038&PID_12E0&MI_00\A&2EE5FA32&0&0000", "Renamed by the user"), "USB base station, renamed");
        Check.True(!WindowsAudio.IsHeadset(@"{1}.BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}_VID&0001038_PID&12E0\C&1", "Headphones (Arctis Nova Pro Wireless)"), "same headset over Bluetooth");
        Check.True(!WindowsAudio.IsHeadset(@"{1}.USB\VID_1038&PID_12CB&MI_00\A&1", "Headphones (Arctis Nova Pro)"), "another SteelSeries headset");
        Check.True(!WindowsAudio.IsHeadset(@"{1}.ROOT\MEDIA\0001", "SteelSeries Sonar - Gaming (Arctis Nova Pro Wireless)"), "Sonar's virtual device");
        Check.True(WindowsAudio.IsHeadset(null, "Headphones (Arctis Nova Pro Wireless)"), "no path: fall back to the name");
        const string nova7 = @"{1}.USB\VID_1038&PID_2202&MI_00\A&1";
        Check.True(WindowsAudio.IsHeadset(nova7, null, 0x2202) && !WindowsAudio.IsHeadset(nova7, null) && !WindowsAudio.IsHeadset(nova7, null, 0x2232), "another headset only when asked for by its id");
        Check.True(WindowsAudio.IsAnyHeadset(nova7, null) && !WindowsAudio.IsAnyHeadset(@"{1}.USB\VID_1038&PID_1702&MI_00\A&1", null), "any known headset, but no mouse or keyboard");
        Check.True(!WindowsAudio.IsAnyHeadset(@"{1}.ROOT\MEDIA\0001", "SteelSeries Sonar - Gaming (Arctis Nova 7)"), "nor a virtual device");
    }
}

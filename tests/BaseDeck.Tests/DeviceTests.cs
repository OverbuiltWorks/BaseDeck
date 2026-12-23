using BaseDeck.Device;
using BaseDeck.Eq;

namespace BaseDeck.Tests;

internal static class DeviceTests
{
    private static byte[] Opcodes(SimulatedStation s) => s.Written.Select(w => w.Payload[0]).ToArray();

    [Test] static async Task ReadsTheStateWithoutWritingAnything()
    {
        var sim = new SimulatedStation { Volume = 13, Gain = 1, Noise = 1, Transparency = 4, MicVolume = 9, Sidetone = 2, AutoOff = 3, SonarMode = true };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.True(s.Responding && s.HeadsetOnline, "online");
        Check.Equal("75,100,13,1,Transparency,4,9,2,3,True", $"{s.HeadsetBattery},{s.SpareBattery},{s.StationVolume},{s.Gain},{s.Noise},{s.TransparencyLevel},{s.MicVolume},{s.Sidetone},{s.AutoOff},{s.SonarModeOn}");
        Check.True(s.CustomEq!.SequenceEqual(sim.Eq.Select(HardwareEq.Decode)), "EQ");
        Check.True(Opcodes(sim).All(StationProtocol.IsQuery), "queries only");
        Check.Equal(null, d.ReadOnlyReason, "read-only reason");
    }

    [Test] static async Task RefusesToWriteBeforeTheLayoutIsConfirmed()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        try { await d.SetGainAsync(true); throw new Exception("should have been refused"); } catch (StationUnavailableException) { }
        Check.Equal(0, sim.Written.Count, "reports written");
        await d.ReadStateAsync();
        await d.SetGainAsync(false);
        Check.Equal(1, sim.Gain);
    }

    [Test] static async Task AnUnfamiliarLayoutMakesItReadOnly()
    {
        var sim = new SimulatedStation { Corrupt = (op, r) => { if (op == StationProtocol.Station) r[0x03] = 200; return r; } };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.True(s.Responding && s.StationVolume == null, "answers, but nothing is believed");
        Check.True(d.ReadOnlyReason != null, "read-only");
        try { await d.SaveAsync(); throw new Exception("should have been refused"); } catch (StationUnavailableException) { }
        Check.True(Opcodes(sim).All(StationProtocol.IsQuery), "nothing written");
    }

    [Test] static async Task OneGarbledReplyIsAskedForAgain()
    {
        int n = 0;
        var sim = new SimulatedStation { Corrupt = (op, r) => { if (op == StationProtocol.Station && n++ == 0) r[0x07] = 0xFF; return r; } };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.Equal(null, d.ReadOnlyReason, "read-only reason");
        Check.Equal(28, s.StationVolume);
    }

    [Test] static async Task AnEmptyReplyIsNotTakenForFullVolumeAndDeepCuts()
    {
        var sim = new SimulatedStation { Corrupt = (op, r) => { if (op == StationProtocol.Station) Array.Clear(r, 2, 62); return r; } };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.True(s.StationVolume == null && s.CustomEq == null && d.ReadOnlyReason != null, "not believed");
        sim.Corrupt = null;
        sim.Eq = new byte[10]; // only the EQ isn't known yet
        s = await d.ReadStateAsync();
        Check.True(s.StationVolume == 28 && s.CustomEq == null && d.ReadOnlyReason == null, "the rest is");
        sim.Eq = [0, 40, 0, 10, 10, 30, 5, 0, 0, 0]; // a real, if extreme, curve
        Check.Equal(-10.0, (await d.ReadStateAsync()).CustomEq![0]);
    }

    [Test] static async Task AHeadsetThatOnlyChargesIsNotOnline()
    {
        var sim = new SimulatedStation { Charging = true, Link = 0x04 };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.True(!s.HeadsetOnline && s.HeadsetCharging, "charging but off");
        sim.Link = 0x08;
        Check.True((await d.ReadBatteryAsync())!.Value.Online, "linked");
    }

    [Test] static async Task DialCommandsAreInTheDocumentedOrderWithNothingInBetween()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        await d.ReadStateAsync();
        sim.Written.Clear();
        await Task.WhenAll(d.SetDialAsync(false), d.SetStationVolumeAsync(20), d.SetDialAsync(true));
        Check.Equal("4900,8D00,2514,8D01,4901", string.Join(",", sim.Written.Select(w => $"{w.Payload[0]:X2}{w.Payload[1]:X2}")));
        var t = sim.Written.Select(w => w.Tick).ToArray();
        Check.True(t[1] - t[0] >= 280 && t[2] - t[1] >= 280, "time to change mode");
    }

    [Test] static async Task OnlyKnownCommandsAndValuesCanBeSent()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        await d.ReadStateAsync();
        int before = sim.Written.Count;
        byte[][] bad =
        [
            [0xEB], [0x01], [0x00], [0x3D, 1], [], [0x25, 57], [0x25, 255], [0x25], [0x27, 0], [0x27, 3], [0x2E, 19], [0x2E, 255], [0x33, 1, 2], [0x33, 0, 0, 0, 0, 0, 0, 0, 0, 0, 41],
            [0x37, 0], [0x37, 11], [0x39, 4], [0xB9, 0], [0xB9, 11], [0xBD, 3], [0xBF, 0], [0xC1, 7], [0x49, 2], [0x8D, 2], [0x09, 1], [0xB0, 1],
        ];
        foreach (var p in bad)
        {
            try { await d.SendAsync(p); throw new Exception($"{Convert.ToHexString(p)} went out"); }
            catch (InvalidOperationException) { }
        }
        for (int op = 0; op < 256; op++)
            if (!StationProtocol.IsQuery((byte)op) && op is not (StationProtocol.Save or StationProtocol.ScreenBack)) Check.True(!StationProtocol.IsAllowed([(byte)op]), $"bare opcode {op:X2} refused");
        Check.Equal(before, sim.Written.Count, "reports written");
        Check.Throws<OverflowException>(() => d.SelectEqPresetAsync(-1).Wait(), "slot -1");
        await d.SetSidetoneAsync(99); await d.SetMicVolumeAsync(-5); await d.SetStationVolumeAsync(999);
        Check.Equal("3,1,56", $"{sim.Sidetone},{sim.MicVolume},{sim.Volume}", "clamped");
    }

    [Test] static async Task CommandsArePacedAlsoUnderLoad()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        await d.ReadStateAsync();
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => i % 3 == 0 ? d.QueryAsync(StationProtocol.Station) : (Task)d.SetStationVolumeAsync(20 + i)));
        var ticks = sim.Written.Select(w => w.Tick).ToArray();
        for (int i = 1; i < ticks.Length; i++) Check.True(ticks[i] - ticks[i - 1] >= NovaProDevice.PaceMs - 16, $"gap {i}: {ticks[i] - ticks[i - 1]} ms"); // 16 ms: timer resolution
    }

    [Test] static async Task ALateReplyIsNotTakenForTheAnswerToANewerQuery()
    {
        int n = 0;
        var sim = new SimulatedStation { Volume = 30 };
        using var d = sim.Open();
        await d.ReadStateAsync();
        sim.ReplyDelayMs = op => op == StationProtocol.Station && n++ == 0 ? 480 : 40; // slower than the 400 ms this query waits
        Check.True(await d.ReadStationAsync() == null, "the first query times out");
        await d.SetStationVolumeAsync(10);
        var r = await d.ReadStationAsync();
        Check.Equal(10, r!.Value.Volume, "the volume after the change");
    }

    [Test] static async Task RepliesForOtherQueriesAreNotMixedUp()
    {
        var sim = new SimulatedStation { ReplyDelayMs = op => op == StationProtocol.Status ? 90 : 5 };
        using var d = sim.Open();
        var status = d.QueryAsync(StationProtocol.Status);
        var station = d.QueryAsync(StationProtocol.Station);
        Check.Equal(StationProtocol.Status, (await status)![1]);
        Check.Equal(StationProtocol.Station, (await station)![1]);
    }

    [Test] static async Task SilenceIsNoticedAndNeverHangs()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        bool gone = false;
        d.Disconnected += () => gone = true;
        await d.ReadStateAsync();
        sim.ReplyDelayMs = _ => -1; // as after waking from sleep
        for (int i = 0; i < NovaProDevice.MaxSilence; i++) Check.True(await d.QueryAsync(StationProtocol.Station, 60) == null, "no answer");
        Check.True(gone, "treated as disconnected");
        var mute = new SimulatedStation { ReplyDelayMs = _ => -1 };
        using var m = mute.Open();
        Check.True(!(await m.ReadStateAsync()).Responding, "never answered");
        Check.True(m.ReadOnlyReason != null, "and may not be written to");
    }

    [Test] static async Task UnpluggingEndsWaitingQueriesAndIsReportedOnce()
    {
        var sim = new SimulatedStation { ReplyDelayMs = _ => -1 };
        using var d = sim.Open();
        int gone = 0;
        d.Disconnected += () => Interlocked.Increment(ref gone);
        var q = d.QueryAsync(StationProtocol.Station, 10_000);
        await Task.Delay(80);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        sim.Unplug();
        Check.True(await q == null, "no reply");
        Check.True(clock.ElapsedMilliseconds < 2000, "at once");
        await Task.Delay(50);
        Check.Equal(1, gone, "disconnect events");
    }

    [Test] static async Task WriteErrorsReachTheCaller()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        await d.ReadStateAsync();
        sim.FailWrites = true;
        try { await d.SetGainAsync(true); throw new Exception("no error"); } catch (System.IO.IOException) { }
        sim.FailWrites = false;
        await d.SetGainAsync(false); // the queue isn't stuck
        Check.Equal(1, sim.Gain);
    }

    [Test] static void FlashIsWrittenOnceThingsAreQuietAndAtMostEveryHalfMinute()
    {
        var s = new SaveSchedule();
        var t = new DateTime(2026, 1, 1);
        Check.Equal(null, s.DueIn(t), "nothing to save");
        int saves = 0;
        // Ten minutes of someone (or some program) changing a setting every 3 seconds.
        for (int ms = 0; ms < 600_000; ms += 100)
        {
            var now = t.AddMilliseconds(ms);
            if (ms % 3000 == 0) s.Changed(now);
            if (s.DueIn(now) == TimeSpan.Zero) { saves++; s.Saved(now); }
        }
        Check.True(saves is > 0 and <= 21, $"{saves} saves in ten minutes");
        s.Forget();
        Check.Equal(null, s.DueIn(t.AddHours(1)), "forgotten");
    }

    [Test] static async Task BackupIsTakenOnceAndRestoresEverythingButTheVolume()
    {
        var sim = new SimulatedStation(0x12E5) { EqSlot = 1, Gain = 1, Noise = 1, Transparency = 3, MicVolume = 4, Sidetone = 3, MicLed = 2, AutoOff = 1, SonarMode = true, ChatMix = true, HeadsetOn = false };
        var eq = (byte[])sim.Eq.Clone();
        using var d = sim.Open();
        HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync());
        sim.HeadsetOn = true;
        HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync()); // now the headset's own settings are known too
        await d.SetCustomEqAsync(new double[10]); await d.SetGainAsync(true); await d.SetNoiseModeAsync(NoiseMode.Anc); await d.SetTransparencyAsync(9);
        await d.SetMicVolumeAsync(10); await d.SetSidetoneAsync(0); await d.SetMicLedAsync(10); await d.SetAutoOffAsync(6); await d.SetDialAsync(false); await d.SetStationVolumeAsync(5);
        HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync()); // must not replace the first one
        await HeadsetBackup.Load(d.ProductId)!.RestoreAsync(d);
        Check.Equal("1,1,1,3,4,3,2,1,True,True,5", $"{sim.EqSlot},{sim.Gain},{sim.Noise},{sim.Transparency},{sim.MicVolume},{sim.Sidetone},{sim.MicLed},{sim.AutoOff},{sim.SonarMode},{sim.ChatMix},{sim.Volume}");
        Check.True(sim.Eq.SequenceEqual(eq), "custom EQ is back");
    }

    [Test] static async Task ABackupThatCannotBeReadIsNotReplaced()
    {
        var sim = new SimulatedStation(0x225D) { Gain = 1 };
        using var d = sim.Open();
        HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync());
        var file = System.IO.Path.Combine(AppEnv.DataDir, "headset-before-225D.json");
        sim.Gain = 2;
        using (System.IO.File.Open(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Delete))
            Check.Equal(null, HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync()), "in use");
        Check.Equal(1, HeadsetBackup.Load(d.ProductId)!.Gain, "the first backup");
        System.IO.File.WriteAllText(file, "\0\0\0");
        Check.Equal(2, HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync())!.Gain, "a new one, since the old one is damaged");
        Check.True(System.IO.File.Exists(file + ".unreadable"), "put aside");
        System.IO.File.Delete(file); System.IO.File.Delete(file + ".unreadable"); System.IO.File.Delete(ErrorLog.FilePath);
    }

    [Test] static async Task ItsOwnEqIsNeverTakenForTheOldOne()
    {
        var sim = new SimulatedStation(0x225D) { Eq = new byte[10], EqSlot = 4 }; // doesn't know its curve yet
        using var d = sim.Open();
        var b = HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync())!;
        b.BeforeEqWrite(d.ProductId);
        await d.SetCustomEqAsync([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        Check.Equal(null, HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync())!.CustomEq, "not known");
        sim.EqSlot = 0;
        await b.RestoreAsync(d);
        Check.Equal(4, sim.EqSlot, "the Custom slot plays again");
        System.IO.File.Delete(System.IO.Path.Combine(AppEnv.DataDir, "headset-before-225D.json"));
    }

    [Test] static async Task AStuckUsbPortCountsAsGone()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        bool gone = false;
        d.Disconnected += () => gone = true;
        await d.ReadStateAsync();
        sim.HangWrites = true;
        for (int i = 0; i < 20 && !gone; i++) await d.ReadStationAsync();
        Check.True(gone, "noticed");
    }

    [Test] static void EventsComeFromTheSameBaseStation()
    {
        const string a = @"\\?\hid#vid_1038&pid_12e0&mi_04&col01#b&22fc1fe5&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        Check.True(NovaProDevice.SameInterface(a, a.Replace("col01", "col02").Replace("&0000#", "&0001#")), "two collections of one station");
        Check.True(!NovaProDevice.SameInterface(a, a.Replace("22fc1fe5", "11aa22bb")), "another station");
        Check.True(!NovaProDevice.SameInterface(a, "nonsense"), "nonsense");
    }
}

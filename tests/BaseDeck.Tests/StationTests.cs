using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BaseDeck.Device;
using BaseDeck.Hid;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The base station's own settings, and its screen going dark and coming back.</summary>
internal static class StationTests
{
    // ---- What may be sent -----------------------------------------------------------------------

    /// <summary>Written out again here on purpose: the whole list, so nothing gets in by accident.</summary>
    private static readonly Dictionary<int, (int From, int To)> OneByte = new()
    {
        [0x25] = (0, 56), [0x27] = (1, 2), [0x2E] = (0, 18), [0x37] = (1, 10), [0x39] = (0, 3), [0x43] = (1, 2), [0x49] = (0, 1), [0x83] = (0, 6), [0x85] = (1, 10), [0x89] = (0, 1),
        [0x8D] = (0, 1), [0xB2] = (0, 1), [0xB3] = (0, 2), [0xB9] = (1, 10), [0xBD] = (0, 2), [0xBF] = (1, 10), [0xC1] = (0, 6), [0xC3] = (0, 1),
    };

    [Test] static void EveryCommandAndValueIsEitherOnTheListOrRefused()
    {
        Check.True(!StationProtocol.IsAllowed([]), "nothing at all");
        for (int op = 0; op < 256; op++)
        {
            Check.Equal(op is 0xB0 or 0x20 or 0x80 or 0x10 or 0x09 or 0x95, StationProtocol.IsAllowed([(byte)op]), $"{op:X2} alone");
            for (int v = 0; v < 256; v++)
            {
                Check.Equal(OneByte.TryGetValue(op, out var r) && v >= r.From && v <= r.To, StationProtocol.IsAllowed([(byte)op, (byte)v]), $"{op:X2} {v:X2}");
                foreach (byte more in (byte[])[0, 1, 255]) Check.True(!StationProtocol.IsAllowed([(byte)op, (byte)v, more]), $"{op:X2} {v:X2} {more:X2}");
            }
            for (int length = 4; length <= 64; length++)
            {
                var p = new byte[length];
                p[0] = (byte)op;
                Check.Equal(op == 0x33 && length == 11 || op == 0x47 && length == 5, StationProtocol.IsAllowed(p), $"{op:X2} with {length} bytes");
            }
        }
        for (int at = 1; at <= 4; at++)
            for (int v = 0; v < 256; v++)
            {
                byte[] mix = [0x47, 1, 2, 3, 4];
                mix[at] = (byte)v;
                Check.Equal(v <= 100, StationProtocol.IsAllowed(mix), $"stream mix byte {at} = {v}");
            }
        Check.True(!StationProtocol.IsAllowed([StationProtocol.Picture, 0, 0, 64, 64]), "a picture isn't a command");
    }

    private static HidDeviceInfo Collection(int product = 0x12E0, int page = 0xFFC0, int feature = 1024, int vendor = 0x1038) =>
        new("x", (ushort)vendor, (ushort)product, (ushort)page, 1, 64, 64, feature);

    [Test] static void OnlyABlackHalfForAKnownScreenMayGoOutAsAFeatureReport()
    {
        var to = Collection();
        foreach (var half in StationProtocol.BlackScreen(1024))
        {
            Check.True(StationProtocol.IsAllowedFeature(to, half), "a black half");
            for (int at = 0; at < half.Length; at++)
                for (int v = 0; v < 256; v++)
                {
                    byte was = half[at];
                    half[at] = (byte)v;
                    Check.Equal(v == was || at == 2 && v is 0 or 64, StationProtocol.IsAllowedFeature(to, half), $"byte {at} = {v:X2}");
                    half[at] = was;
                    if (at > 8 && v == 1) break; // the pixels and the rest: one wrong value each will do
                }
        }
        var black = StationProtocol.BlackScreen(1024)[0];
        for (int length = 0; length < 1024; length += 7) Check.True(!StationProtocol.IsAllowedFeature(to, black.AsSpan(0, length)), $"{length} bytes");
        Check.True(!StationProtocol.IsAllowedFeature(to, new byte[1025]), "too long");
        for (int product = 0; product < 0x10000; product++)
            Check.Equal(product is 0x12E0 or 0x12E5 or 0x225D, StationProtocol.IsAllowedFeature(Collection(product), black), $"product {product:X4}"); // 12E1 is the firmware loader
        Check.True(!StationProtocol.HasScreen(Collection(page: 0xFF00)) && !StationProtocol.HasScreen(Collection(vendor: 0x1039)), "another collection or maker");
        foreach (int feature in new[] { 0, 64, 517, 1025, 4096 }) Check.True(!StationProtocol.HasScreen(Collection(feature: feature)), $"feature length {feature}");
        Check.True(StationProtocol.HasScreen(Collection(feature: 518)), "just large enough");
        var small = StationProtocol.BlackScreen(518)[1];
        Check.True(small.Length == 518 && StationProtocol.IsAllowedFeature(Collection(feature: 518), small) && !StationProtocol.IsAllowedFeature(to, small), "always exactly as long as the device says");
    }

    [Test] static void PixelsAreWhereTheProtocolNotesSay()
    {
        foreach (var (x, y, at, value) in new[] { (0, 0, 6, 0x01), (0, 7, 6, 0x80), (0, 63, 13, 0x80), (1, 0, 14, 0x01), (63, 63, 517, 0x80) })
            Check.Equal((at, value), (StationProtocol.PixelAt(x, y).Byte, 1 << StationProtocol.PixelAt(x, y).Bit), $"pixel {x},{y}");
        Check.Equal(64 * 64, Enumerable.Range(0, 64 * 64).Select(i => StationProtocol.PixelAt(i / 64, i % 64)).Distinct().Count(), "each its own bit");
        var sim = new SimulatedStation();
        var r = new byte[1024];
        r[2] = 64; r[517] = 0x80;
        sim.Draw(r);
        Check.True(sim.Picture![127, 63] && sim.Picture.Cast<bool>().Count(lit => lit) == 1 && !sim.Dark, "the last pixel of the right half");
    }

    [Test] static async Task TheScreenGoesBlackLeftHalfFirstAndComesBack()
    {
        var sim = new SimulatedStation();
        using var d = sim.Open();
        await Check.ThrowsAsync<StationUnavailableException>(d.BlackScreenAsync, "before anything was read");
        await d.ReadStateAsync();
        sim.FailPictures = 2;
        await d.BlackScreenAsync();
        Check.True(sim.Dark, "black, at the third try");
        await d.GiveScreenBackAsync();
        Check.Equal("left,right,back", string.Join(",", sim.ScreenLog));
        sim.FailPictures = 3;
        await Check.ThrowsAsync<IOException>(d.BlackScreenAsync, "then it gives up");
        Check.Equal(0, sim.Written.Count(w => w.Payload[0] is StationProtocol.Save or StationProtocol.Picture), "nothing saved, and no picture among the commands");
        foreach (var (product, feature) in new[] { (0x12E1, 1024), (0x12E0, 64) })
        {
            var other = new SimulatedStation((ushort)product, feature);
            using var o = other.Open();
            await o.ReadStateAsync();
            Check.True(!o.HasScreen, "no screen it knows");
            await Check.ThrowsAsync<InvalidOperationException>(o.BlackScreenAsync, "refused");
            Check.Equal(0, other.ScreenLog.Count, "pictures");
        }
    }

    // ---- The settings ---------------------------------------------------------------------------

    [Test] static async Task TheBaseStationsSettingsAreReadAndSet()
    {
        var sim = new SimulatedStation { Brightness = 3, DimTimer = 6, HomeScreen = 1, LineOut = 2, BluetoothAtPowerUp = 0, CallSound = 2, WirelessMode = 1, StreamMix = [10, 100, 30, 40] };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.Equal("LineOut=2 DimTimer=6 Brightness=3 HomeScreen=1 BluetoothAtPowerUp=0 CallSound=2 WirelessMode=1", string.Join(" ", s.Station.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")));
        Check.Equal(new StreamMix(10, 100, 30, 40), s.StreamMix);
        foreach (var (which, value) in new[] { (StationSetting.LineOut, 1), (StationSetting.DimTimer, 0), (StationSetting.Brightness, 10), (StationSetting.HomeScreen, 0), (StationSetting.BluetoothAtPowerUp, 1), (StationSetting.CallSound, 1), (StationSetting.WirelessMode, 0) })
            await d.SetStationAsync(which, value);
        Check.Equal("1,0,10,0,1,1,0", $"{sim.LineOut},{sim.DimTimer},{sim.Brightness},{sim.HomeScreen},{sim.BluetoothAtPowerUp},{sim.CallSound},{sim.WirelessMode}");
        await Check.ThrowsAsync<InvalidOperationException>(() => d.SetStationAsync(StationSetting.Brightness, 0), "0 isn't quietly made 1");
        Check.Equal(10, sim.Brightness);
    }

    [Test] static async Task ChangingOnePartOfTheStreamMixKeepsTheRest()
    {
        var sim = new SimulatedStation { StreamMix = [10, 77, 30, 40] };
        using var d = sim.Open();
        await d.ReadStateAsync();
        sim.StreamMix[3] = 55; // changed on the base station since
        Check.Equal(new StreamMix(10, 77, 90, 55), await d.SetStreamMixAsync(null, 90, null));
        Check.Equal("10,77,90,55", string.Join(",", sim.StreamMix), "also the byte without a known use");
        await d.SetStreamMixAsync(10, 90, 55);
        Check.Equal(1, sim.Written.Count(w => w.Payload[0] == StationProtocol.Mix), "nothing sent when nothing changes");
        sim.StreamMix = [10, 200, 30, 40];
        await Check.ThrowsAsync<IOException>(() => d.SetStreamMixAsync(1, null, null), "a reply it doesn't understand");
        Check.Equal(null, (await d.ReadStateAsync()).StreamMix, "nor is that shown");
    }

    [Test] static async Task ValuesThatMakeNoSenseOrAreNotKnownYetAreLeftAlone()
    {
        var sim = new SimulatedStation { Brightness = 0, DimTimer = 30, LineOut = 7, HeadsetOn = false };
        using var d = sim.Open();
        var s = await d.ReadStateAsync();
        Check.Equal(null, d.ReadOnlyReason, "the rest of the app works");
        Check.Equal("HomeScreen", string.Join(",", s.Station.Keys), "the only one that is known");
        sim.HeadsetOn = true;
        sim.Transparency = 0; // just linked: everything of the headset still reads as 0
        sim.BluetoothAtPowerUp = sim.CallSound = 0;
        Check.True(!(await d.ReadStateAsync()).Station.ContainsKey(StationSetting.CallSound), "not believed yet");
        sim.Transparency = 5;
        Check.Equal(0, (await d.ReadStateAsync()).Station[StationSetting.CallSound], "a real 0");
    }

    [Test] static async Task BackupsCoverTheBaseStationAndOldOnesStillWork()
    {
        string file = Path.Combine(AppEnv.DataDir, "headset-before-225D.json");
        // One written by 1.0.
        File.WriteAllText(file, """{"Taken":"2026-01-02T03:04:05","EqSlot":1,"Gain":1,"Noise":2,"MicVolume":4,"Sidetone":3,"ChatMix":false,"EqWritten":true}""");
        var sim = new SimulatedStation(0x225D) { HeadsetOn = false, Gain = 2, StreamMix = [1, 2, 3, 4] };
        using var d = sim.Open();
        var b = HeadsetBackup.Load(d.ProductId)!;
        await d.ReadStateAsync();
        await b.RestoreAsync(d);
        Check.Equal("1,1", $"{sim.Gain},{sim.EqSlot}", "the old backup as it is");
        Check.True(!sim.Written.Any(w => OneByte.ContainsKey(w.Payload[0]) && w.Payload[0] is 0x43 or 0x83 or 0x85 or 0x89 or 0xB2 or 0xB3 or 0xC3 or 0x47), "and nothing it doesn't know");

        HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync());
        sim.HeadsetOn = true;
        b = HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync())!; // the headset's part comes later
        Check.True(b is { Sidetone: 3, Station.Count: 7 } && b.Taken.Year == 2026, "the old backup now has the base station too");
        await d.SetStationAsync(StationSetting.Brightness, 1); await d.SetStationAsync(StationSetting.DimTimer, 6); await d.SetStationAsync(StationSetting.HomeScreen, 1); await d.SetStationAsync(StationSetting.LineOut, 2);
        await d.SetStationAsync(StationSetting.BluetoothAtPowerUp, 0); await d.SetStationAsync(StationSetting.CallSound, 2); await d.SetStreamMixAsync(100, 100, 100);
        HeadsetBackup.Keep(d.ProductId, await d.ReadStateAsync()); // must not replace anything
        sim.Written.Clear();
        await HeadsetBackup.Load(d.ProductId)!.RestoreAsync(d);
        Check.Equal("8,2,0,1,1,1,0", $"{sim.Brightness},{sim.DimTimer},{sim.HomeScreen},{sim.LineOut},{sim.BluetoothAtPowerUp},{sim.CallSound},{sim.WirelessMode}");
        Check.Equal("1,2,3,4", string.Join(",", sim.StreamMix));
        Check.True(sim.Written.All(w => w.Payload[0] != (byte)StationSetting.WirelessMode), "the wireless mode was never changed, so it isn't sent");

        // A newer version's names and impossible values are skipped.
        sim.Written.Clear();
        await JsonSerializer.Deserialize<HeadsetBackup>("""{"Station":{"Something":1,"Brightness":0,"DimTimer":261,"HomeScreen":1},"StreamMix":{"Main":300,"Unused":0,"Aux":0,"Mic":0}}""")!.RestoreAsync(d);
        Check.Equal("8901", string.Join(",", sim.Written.Where(w => !StationProtocol.IsQuery(w.Payload[0])).Select(w => $"{w.Payload[0]:X2}{w.Payload[1]:X2}")));
        File.Delete(file);
    }

    // ---- When the screen goes dark: a clock that only moves when told to -----------------------------

    private sealed class Night
    {
        public readonly ScreenCare Care = new();
        public DateTime Now = new(2026, 1, 1);
        public DateTime Input = new(2026, 1, 1);
        public bool Gg, Refuses;
        public string Log = "";
        public int Looks;
        /// <summary>Someone uses the PC at this time and gets the screen to work. Only seen by looking.</summary>
        public DateTime? Comes;

        /// <summary>Time goes by; it is looked at only as often as the plan says.</summary>
        public void Pass(TimeSpan time)
        {
            for (var end = Now + time; ;)
            {
                Act();
                if (Care.NextLook(Now, Now - Input, Gg) is not { } next || Now + next > end) { Now = end; return; }
                Now += next;
            }
        }

        public void Act()
        {
            if (Comes <= Now) { Input = Comes.Value; Comes = null; Refuses = false; }
            for (Looks++; Care.Look(Now, Now - Input, Gg) is var step && step != ScreenCare.Step.None;)
            {
                bool refused = Refuses && step == ScreenCare.Step.GoDark;
                Log += refused ? "refused " : step == ScreenCare.Step.GoDark ? "dark " : "back ";
                if (refused) Care.Failed(step, Now); else Care.Done(step);
            }
        }
    }

    private static TimeSpan Min(double m) => TimeSpan.FromMinutes(m);

    [Test] static void NothingHappensWhenItIsOff()
    {
        var n = new Night();
        n.Pass(Min(600));
        n.Care.Locked = true;
        n.Pass(Min(600));
        Check.Equal("", n.Log);
        Check.Equal(2, n.Looks, "not even looked at");
    }

    [Test] static void DarkAfterTheChosenTimeAndBackWithTheFirstKey()
    {
        var n = new Night();
        n.Care.SetMinutes(10);
        n.Pass(Min(9.9));
        Check.Equal("", n.Log);
        Check.True(n.Looks <= 2, "one look when it is due, not a poll");
        n.Pass(Min(0.2));
        Check.Equal("dark ", n.Log);
        n.Pass(Min(480));
        Check.Equal("dark ", n.Log, "sent once in a whole night");
        n.Input = n.Now;
        n.Pass(TimeSpan.FromSeconds(1));
        Check.Equal("dark back ", n.Log);
        n.Pass(Min(5));
        Check.True(n.Care.OwnScreen, "and it stays");
        n.Pass(Min(6));
        Check.Equal("dark back dark ", n.Log);
    }

    [Test] static void TheDialAndTheHeadsetCountAsSomeoneBeingThere()
    {
        var n = new Night();
        n.Care.SetMinutes(5);
        n.Pass(Min(4));
        n.Care.Touched(n.Now);
        n.Pass(Min(4.9));
        Check.Equal("", n.Log, "still there");
        n.Pass(Min(0.2));
        n.Care.Touched(n.Now);
        n.Act();
        Check.Equal("dark back ", n.Log, "wakes");
        n.Pass(Min(5.1));
        Check.Equal("dark back dark ", n.Log, "and goes dark again by itself");
    }

    [Test] static void LockingWindowsIsEnough()
    {
        var n = new Night();
        n.Care.SetMinutes(30);
        n.Care.Locked = true;
        n.Pass(TimeSpan.FromSeconds(9));
        Check.Equal("", n.Log);
        n.Pass(TimeSpan.FromSeconds(2));
        Check.Equal("dark ", n.Log);
        n.Input = n.Now; // typing the PIN
        n.Pass(TimeSpan.FromSeconds(1));
        n.Care.Locked = false;
        n.Pass(Min(20));
        Check.Equal("dark back ", n.Log);
    }

    [Test] static void GgIsLeftAlone()
    {
        var n = new Night { Gg = true };
        n.Care.SetMinutes(5);
        n.Pass(Min(60));
        Check.Equal("", n.Log, "never while it runs");
        n.Gg = false;
        n.Act();
        Check.Equal("dark ", n.Log);
        n.Gg = true;
        n.Act();
        n.Pass(Min(60));
        Check.Equal("dark back ", n.Log, "given back once when it starts");
    }

    [Test] static void AfterACrashTheScreenIsSettledFirst()
    {
        var n = new Night();
        n.Care.Connected(leftDark: true);
        n.Act();
        Check.Equal("back ", n.Log, "also when the feature is off");
        n = new Night();
        n.Care.SetMinutes(5);
        n.Now += Min(300); // the PC woke up at night by itself
        n.Care.Connected(leftDark: true);
        n.Act();
        Check.Equal("dark ", n.Log, "nobody there: no flash of light");
    }

    [Test] static void AfterADrawingOfItsOwnItIsMadeDarkAgain()
    {
        var n = new Night();
        n.Care.SetMinutes(5);
        n.Care.MayHaveRedrawn();
        n.Act();
        Check.Equal("", n.Log, "nothing to repeat");
        n.Pass(Min(6));
        n.Care.MayHaveRedrawn();
        n.Act();
        n.Act();
        Check.Equal("dark dark ", n.Log);
    }

    [Test] static void FailuresAreNotRepeatedWithoutEnd()
    {
        var c = new ScreenCare();
        var t = new DateTime(2026, 1, 1);
        c.SetMinutes(5);
        Check.Equal(ScreenCare.Step.GoDark, c.Look(t, Min(5), false));
        c.Failed(ScreenCare.Step.GoDark, t);
        Check.Equal(ScreenCare.Step.GiveBack, c.Look(t, Min(5), false), "half of it may be black");
        c.Failed(ScreenCare.Step.GiveBack, t);
        Check.Equal(ScreenCare.Step.None, c.Look(t, Min(5), false), "a pause");
        Check.Equal(ScreenCare.Retry, c.NextLook(t, Min(5), false));
        Check.Equal(ScreenCare.Step.GiveBack, c.Look(t += ScreenCare.Retry, Min(5), false), "but the screen is given back in the end");
        c.Done(ScreenCare.Step.GiveBack);
        Check.True(c.Look(t, Min(50), false) == ScreenCare.Step.None && c.NextLook(t, Min(50), false) == Min(5), "not tried again the same night");
        c.Look(t, TimeSpan.Zero, false);
        Check.Equal(ScreenCare.Step.GoDark, c.Look(t, Min(5), false), "tried again the next time");
    }

    [Test] static void AfterARefusalItIsTriedAgainTheNextTimeNobodyIsThere()
    {
        var n = new Night { Refuses = true };
        n.Care.SetMinutes(5);
        n.Pass(Min(480));
        Check.Equal("refused back ", n.Log, "once in a whole night");
        Check.True(n.Looks < 110, $"and hardly any work: {n.Looks} looks");
        n = new Night { Refuses = true };
        n.Comes = n.Now + Min(482);
        n.Care.SetMinutes(5);
        n.Pass(Min(486.9));
        Check.Equal("refused back ", n.Log, "still there");
        n = new Night { Refuses = true };
        n.Comes = n.Now + Min(482);
        n.Care.SetMinutes(5);
        n.Pass(Min(487.1));
        Check.Equal("refused back dark ", n.Log);

        n = new Night { Refuses = true };
        n.Care.SetMinutes(30);
        n.Care.Locked = true;
        n.Comes = n.Now + Min(1); // moves the mouse, and is gone again before anyone looks
        n.Pass(Min(31));
        Check.Equal("refused back dark ", n.Log);
    }

    // ---- In the window ---------------------------------------------------------------------------

    private const string After5 = """{"ScreenOffMinutes":5}""";
    private static string Screen(WindowTests.Rig r) => string.Join(",", r.Station!.ScreenLog);
    private static byte[] Commands(SimulatedStation s) => s.Written.Select(w => w.Payload[0]).Where(op => !StationProtocol.IsQuery(op)).ToArray();
    private static void Click(ButtonBase b) => b.RaiseEvent(new(ButtonBase.ClickEvent));
    private static StationCard Card(WindowTests.Rig r) => r.Window.BaseStation;

    [Test] static Task ByDefaultTheScreenIsNeverTouched() => WindowTests.Run("{}", r => r.PcIdle = Min(600), async r =>
    {
        await r.Connected();
        r.Window.SetLocked(true);
        await Task.Delay(800);
        r.Window.Pause("sleep", MainWindow.PauseReason.Sleep);
        Check.True(Screen(r) == "" && Commands(r.Station!).Length == 0 && Card(r).Away.SelectedIndex == 0, "off");
    });

    [Test] static Task TheScreenGoesDarkAndWakesWithTheMouse() => WindowTests.Run(After5, _ => { }, async r =>
    {
        await r.Connected();
        var s = r.Station!;
        Check.Equal(1, Card(r).Away.SelectedIndex, "shown as chosen");
        Check.Equal("", Screen(r));
        r.PcIdle = Min(6);
        r.Window.SetLocked(true); // looks at once, like the timer when it is due
        await Check.Eventually(() => s.Dark && ScreenCare.LeftDark, "dark, and noted");
        await Task.Delay(1300);
        Check.Equal("left,right", Screen(r), "sent once");
        r.PcIdle = TimeSpan.Zero;
        await Check.Eventually(() => s.Picture == null && !ScreenCare.LeftDark, "back with the mouse");
        Check.Equal("left,right,back", Screen(r));
        r.Window.SetLocked(false); // unlocked without a key, by a fingerprint
        r.PcIdle = Min(6);
        await Task.Delay(700);
        Check.True(s.Picture == null, "someone was just there");
        Card(r).Away.SelectedIndex = 0;
        Check.Equal(0, AppSettings.Load().ScreenOffMinutes, "turned off, and remembered");
        Check.Equal(0, s.Saves, "nothing is written to flash for this");
    });

    [Test] static Task TheDialWakesTheScreen() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "dark");
        r.Station!.TurnKnob(20);
        await Check.Eventually(() => r.Station.Picture == null, "back");
        await Task.Delay(700);
        Check.Equal("left,right,back", Screen(r), "and stays");
    });

    [Test] static void AControllerCountsFromTheSecondLookAndEmptySlotsAreRarelyAsked()
    {
        var slots = new uint?[] { 7, null, null, null };
        var asked = new int[4];
        var c = new GameControllers(i => { asked[i]++; return slots[i]; });
        var t = new DateTime(2026, 1, 1);
        Check.Equal(null, c.Used(t), "where it stands");
        for (int i = 0; i < 20; i++) c.Used(t += ScreenCare.Watch);
        Check.Equal(null, c.Used(t), "lying on the table");
        Check.Equal("22,3,3,3", string.Join(",", asked), "looks in ten seconds");
        slots[0] = 8;
        Check.Equal(t += Min(5), c.Used(t), "used");
        Check.Equal(t, c.Used(t + Min(1)), "not since then");
        slots[0] = null; // its battery is empty
        Check.Equal(t, c.Used(t + Min(2)), "that isn't someone");
        slots[2] = 1;
        Check.Equal(t += Min(3), c.Used(t), "switched on");
    }

    /// <summary>A stick at rest never stands quite still, and XInput counts every wobble.</summary>
    [Test] static void AWaveringStickIsNobodyPlaying()
    {
        uint rest = XInput.Held(0, 0, 0, 0, 0, 0, 0);
        foreach (short x in new short[] { 1, -300, 2500, -7849, 7849 }) Check.Equal(rest, XInput.Held(0, 12, 30, x, (short)-x, (short)(x / 2), x), $"a stick {x} off its middle");
        Check.Equal(XInput.Held(0, 0, 0, 20500, 0, 0, 0), XInput.Held(0, 0, 0, 20900, 0, 0, 0), "held still, more or less");
        var held = new[]
        {
            rest, XInput.Held(0x1000, 0, 0, 0, 0, 0, 0), XInput.Held(0x0001, 0, 0, 0, 0, 0, 0), XInput.Held(0, 200, 0, 0, 0, 0, 0), XInput.Held(0, 0, 200, 0, 0, 0, 0),
            XInput.Held(0, 0, 0, 9000, 0, 0, 0), XInput.Held(0, 0, 0, -9000, 0, 0, 0), XInput.Held(0, 0, 0, short.MaxValue, 0, 0, 0), XInput.Held(0, 0, 0, short.MinValue, 0, 0, 0),
            XInput.Held(0, 0, 0, 0, 9000, 0, 0), XInput.Held(0, 0, 0, 0, 0, 9000, 0), XInput.Held(0, 0, 0, 0, 0, 0, -9000),
        };
        Check.Equal(held.Length, held.Distinct().Count(), "everything that is moved or pressed makes a difference");
    }

    [Test] static Task PlayingWithAControllerKeepsTheScreenOnAndWakesIt() => WindowTests.Run(After5, r => { r.Controllers[1] = 5; r.PcIdle = Min(4); }, async r =>
    {
        await r.Connected();
        await Task.Delay(700);
        var (w, s) = (r.Window, r.Station!);
        r.PcIdle = Min(6);
        r.Controllers[1] = 6; // played since the last look
        s.Push(0xB5, 4, 1, 8); // reads everything again and looks then, like the timer when it is due
        await Task.Delay(1000);
        Check.True(s.Picture == null && Screen(r) == "", "not dark: " + Screen(r));
        w.SetLocked(true);
        await Check.Eventually(() => s.Dark, "with Windows locked nobody plays");
        r.Controllers[1] = 7;
        await Task.Delay(1200);
        Check.True(s.Dark, "whatever moves then");
    });

    [Test] static Task AControllerWakesTheScreen() => WindowTests.Run(After5, r => { r.Controllers[0] = 5; r.PcIdle = Min(6); }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "nobody has touched it");
        await Task.Delay(1200);
        Check.True(r.Station!.Dark, "still nobody");
        r.Controllers[0] = 6;
        await Check.Eventually(() => r.Station.Picture == null, "back");
        await Task.Delay(1200);
        Check.Equal("left,right,back", Screen(r), "and stays");
    });

    [Test] static Task ControllersAreNotAskedWithoutAReason() => WindowTests.Run("{}", r => r.Controllers[0] = 5, async r =>
    {
        await r.Connected();
        r.Station!.TurnKnob(20);
        await Task.Delay(1500);
        Check.Equal(0, r.ControllerLooks, "looks while the screen is left alone");
        Card(r).Away.SelectedIndex = 1;
        await Task.Delay(1500);
        Check.True(r.ControllerLooks is >= 4 and < 20, $"and only now and then while it is on: {r.ControllerLooks}");
    });

    [Test] static async Task TheScreenStaysOnDuringAGameFromTheList()
    {
        var p = new Games.SimulatedPrograms();
        await WindowTests.Run(After5Games, r => { r.Programs = p; r.GameTimes = GameTests.Quick; p.Show(new(10, "a.exe", @"D:\A\a.exe")); r.PcIdle = Min(6); }, async r =>
        {
            await r.Connected();
            await Task.Delay(1200);
            Check.True(Screen(r) == "", "played with a controller Windows doesn't know: " + Screen(r));
            r.Window.SetLocked(true);
            await Check.Eventually(() => r.Station!.Dark, "but not with Windows locked");
        });
    }
    private const string After5Games = """{"ScreenOffMinutes":5,"Games":[{"Name":"Alpha","Path":"D:\\A\\a.exe","Preset":"BaseDeck|Footsteps"}]}""";

    private const string After5WithDial = """{"ScreenOffMinutes":5,"MixDial":true}""";

    [Test] static Task AMixDialThatWaversDoesNotWakeTheScreenButTurningItDoes() => WindowTests.Run(After5WithDial, r => r.PcIdle = Min(6), async r =>
    {
        var s = r.Station!;
        await MixTests.DialOurs(r);
        await Check.Eventually(() => s.Dark, "dark");
        await Task.Delay(1200);
        int before = s.ScreenLog.Count;
        s.TurnMix(99, 100); // nobody touched it
        await Task.Delay(100);
        s.TurnMix(100, 100);
        await Task.Delay(700);
        Check.True(s.Dark && s.ScreenLog.Count == before && r.Window.MixPosition == 0, "still dark: " + Screen(r));
        s.TurnMix(80, 100);
        await Check.Eventually(() => s.Picture == null && r.Window.MixPosition == 20, "back");
    });

    [Test] static Task GoingToSleepWhileDarkEndsWithADarkScreen() => WindowTests.Run(After5WithDial, r => r.PcIdle = Min(6), async r =>
    {
        var s = r.Station!;
        await MixTests.DialOurs(r);
        await Check.Eventually(() => s.Dark, "dark");
        s.Written.Clear();
        s.ScreenLog.Clear();
        r.Window.Pause("sleep", MainWindow.PauseReason.Sleep);
        Check.True(Commands(s).SequenceEqual(new byte[] { 0x49, 0x8D }) && !s.ChatMix, "the dial is given back");
        Check.True(Screen(r) == "left,right" && s.Dark, "and black sent once more, in case the base station drew something for that: " + Screen(r));
    });

    [Test] static Task SwitchingTheHeadsetOnWakesTheScreenButSwitchingItOffDoesNot() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        var s = r.Station!;
        await Check.Eventually(() => s.Dark, "dark");
        s.HeadsetOn = false;
        await r.Window.PollBatteryAsync();
        await Check.Eventually(() => Screen(r) == "left,right,left,right", "the base station showed that, so it is made dark again: " + Screen(r));
        await r.Window.PollBatteryAsync();
        await Task.Delay(700);
        Check.Equal("left,right,left,right", Screen(r), "only when something changed");
        s.HeadsetOn = true;
        await r.Window.PollBatteryAsync();
        await Check.Eventually(() => s.Picture == null, "back");
    });

    [Test] static Task GgGetsTheScreen() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "dark");
        r.Gg = true; // starts while it is dark
        await r.Window.PollBatteryAsync();
        await Check.Eventually(() => r.Station!.Picture == null && !ScreenCare.LeftDark, "given back");
        Check.True(Card(r).AwayNote.Text.Contains("GG"), "said why");
        await Task.Delay(700);
        r.Window.Pause("sleep", MainWindow.PauseReason.Sleep);
        Check.Equal("left,right,back", Screen(r), "also not for sleep");
    });

    [Test] static Task GgThatJustStartedIsNoticedBeforeDrawing() => WindowTests.Run(After5, _ => { }, async r =>
    {
        await r.Connected();
        r.Gg = true; // not noticed yet
        r.PcIdle = Min(6);
        r.Window.SetLocked(true);
        await Task.Delay(700);
        Check.Equal("", Screen(r));
    });

    [Test] static Task ClosingGivesTheScreenBack() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "dark");
        r.Window.ForceClose();
        Check.Equal("left,right,back", Screen(r));
        Check.True(!ScreenCare.LeftDark, "nothing left to do");
    });

    [Test] static Task ShuttingDownLeavesItDarkOnlyIfBaseDeckComesBack() => WindowTests.Run(After5, r => r.StartsAtSignIn = true, async r =>
    {
        await r.Connected();
        Check.True(Card(r).AwayNote.Text.Contains("is shut down"), Card(r).AwayNote.Text);
        r.Window.EndSession(pcGoesOff: true);
        Check.True(r.Station!.Dark && ScreenCare.LeftDark, "dark before the window is gone");
    });

    [Test] static Task WithoutStartAtSignInTheScreenStaysOnAtShutdown() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "dark");
        Check.True(Card(r).AwayNote.Text.Contains("start at sign-in"), Card(r).AwayNote.Text);
        r.Window.EndSession(pcGoesOff: true);
        Check.True(r.Station!.Picture == null && !ScreenCare.LeftDark, "given back");
    });

    [Test] static Task SleepIsDarkAndWakingUpIsNot() => WindowTests.Run(After5, _ => { }, async r =>
    {
        await r.Connected();
        r.Window.Pause("sleep", MainWindow.PauseReason.Sleep);
        Check.True(r.Station!.Dark && ScreenCare.LeftDark, "dark before Windows sleeps");
        await r.Window.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await r.Connected();
        await Check.Eventually(() => r.Station.Picture == null && !ScreenCare.LeftDark, "back");
    });

    [Test] static Task AnotherWindowsUserGetsTheScreenBack() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Station!.Dark, "dark");
        r.Window.Pause("other user");
        Check.True(r.Station!.Picture == null && !ScreenCare.LeftDark, "back");
    });

    [Test] static Task ACrashWhileItWasDarkIsPutRightAtTheNextStart() => WindowTests.Run("{}", _ => { }, async r =>
    {
        ScreenCare.NoteDark(); // as a crash leaves it; the window hasn't connected yet
        await r.Connected();
        await Check.Eventually(() => Screen(r) == "back" && !ScreenCare.LeftDark, "given back, although the feature is off: " + Screen(r));
    });

    [Test] static Task UnpluggedWhileDark() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        var s = r.Station!;
        await Check.Eventually(() => s.Dark, "dark");
        r.Station = null;
        s.Unplug();
        await Check.Eventually(() => r.Window.ConnText.Text == "Base station not found", "noticed");
        r.PcIdle = TimeSpan.Zero;
        await Task.Delay(700);
        Check.True(ScreenCare.LeftDark, "not forgotten");
        r.Station = s;
        await r.Connected();
        await Check.Eventually(() => s.Picture == null && !ScreenCare.LeftDark, "back");
        Check.True(!r.Window.Notices.IsShown("screen"), "no complaint");
    });

    [Test] static Task AScreenThatRefusesIsExplainedAndNotNagged() => WindowTests.Run(After5, r => { r.PcIdle = Min(6); r.Station!.FailPictures = 1000; }, async r =>
    {
        await r.Connected();
        await Check.Eventually(() => Card(r).AwayNote.Text.Contains("didn't turn its screen off"), "explained");
        int left = r.Station!.FailPictures;
        await Task.Delay(1200);
        Check.Equal(left, r.Station.FailPictures, "not tried over and over");
        Check.True(r.Station.Picture == null && !ScreenCare.LeftDark, "its own screen");
        Check.True(File.ReadAllText(ErrorLog.FilePath).Contains("IOException"), "and what went wrong can be looked up");
        File.Delete(ErrorLog.FilePath);
    });

    [Test] static Task APhoneThatComesAndGoesDoesNotLeaveTheScreenOn() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        await Check.Eventually(() => Screen(r) == "left,right", "dark");
        r.Station!.Push(0xB5, 4, 1, 8);
        await Check.Eventually(() => Screen(r) == "left,right,left,right", "made dark again: " + Screen(r));
    });

    [Test] static Task AGarbledReplyDoesNotLeaveTheScreenDarkForGood() => WindowTests.Run(After5, r => r.PcIdle = Min(6), async r =>
    {
        await r.Connected();
        var s = r.Station!;
        await Check.Eventually(() => s.Dark, "dark");
        s.Corrupt = (op, x) => { if (op == 0xB0) x[6] = 0x77; return x; };
        s.Push(0xB5, 4, 1, 8); // makes it read everything
        await Check.Eventually(() => File.Exists(ErrorLog.FilePath), "it reads only");
        await Task.Delay(2600); // it reads once more, two seconds later
        File.Delete(ErrorLog.FilePath);
        s.Corrupt = null;
        r.PcIdle = TimeSpan.Zero;
        await Task.Delay(700);
        Check.True(s.Dark, "nothing may be written yet");
        s.Push(0xB5, 4, 1, 8);
        await Check.Eventually(() => s.Picture == null, "back once the replies are right again", 5000);
    });

    [Test] static Task ClosingBeforeTheLastRunIsPutRightDoesThatFirst() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        ScreenCare.NoteDark(); // not looked at yet
        r.Window.ForceClose();
        Check.True(Screen(r) == "back" && !ScreenCare.LeftDark, "given back: " + Screen(r));
    });

    [Test] static Task ScrollingThePageDoesNotChangeAChoice() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabSettings);
        await Ui.Idle();
        var c = Card(r);
        foreach (var list in new[] { c.Away, c.Dim })
        {
            r.Window.PageSettings.ScrollToTop();
            await Ui.Idle();
            int was = list.SelectedIndex;
            list.Focus();
            var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120) { RoutedEvent = System.Windows.UIElement.PreviewMouseWheelEvent };
            list.RaiseEvent(wheel);
            await Ui.Idle();
            Check.True(wheel.Handled && list.SelectedIndex == was && r.Window.PageSettings.VerticalOffset > 0, $"the page scrolls: {r.Window.PageSettings.VerticalOffset}");
        }
        Check.Equal(0, Commands(r.Station!).Length, "commands");
    });

    [Test] static Task AnUnknownNumberOfMinutesBecomesOneThatIsShown() => WindowTests.Run("""{"ScreenOffMinutes":2000000000}""", r => r.PcIdle = Min(29), async r =>
    {
        await r.Connected();
        Check.Equal(3, Card(r).Away.SelectedIndex, "shown");
        Check.Equal("", Screen(r), "and done");
        Check.Equal("0,0,5,5,10,30", string.Join(",", new[] { -7, 0, 3, 6, 11, 60 }.Select(ScreenCare.Nearest)));
    });

    [Test] static Task AReadOnlyBaseStationIsSentNothingAtAll() => WindowTests.Run(After5, r =>
    {
        r.PcIdle = Min(6);
        r.Station!.Corrupt = (op, x) => { if (op == 0xB0) x[6] = 0x77; return x; };
    }, async r =>
    {
        ScreenCare.NoteDark();
        await Check.Eventually(() => r.Window.Notices.IsShown("model"), "read-only", 9000);
        r.Window.SetLocked(true);
        r.Station!.Push(0x25, 5);
        await Task.Delay(800);
        File.Delete(ErrorLog.FilePath);
        var c = Card(r);
        Check.True(!c.Brightness.IsEnabled && !c.Dim.IsEnabled && !c.HomeSimple.IsEnabled && !c.CallMute.IsEnabled && !c.WirelessRange.IsEnabled && !c.LineStream.IsEnabled && !c.Bluetooth.IsEnabled, "controls off");
        Check.True(c.AwayNote.Text.Contains("only reads"), c.AwayNote.Text);
        r.Window.ForceClose();
        Check.True(Commands(r.Station).Length == 0 && Screen(r) == "", "nothing sent");
    });

    [Test] static Task ChoosingOnTheCardSendsOneChangeAndSavesOnce() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (c, s) = (Card(r), r.Station!);
        Check.True(c.Brightness.Value == 8 && c.Dim.SelectedIndex == 2 && c.HomeDetailed.IsChecked == true && c.LineSpeakers.IsChecked == true && c.Bluetooth.IsChecked == true
            && c.CallQuieter.IsChecked == true && c.WirelessSpeed.IsChecked == true, "shows what the base station has");
        for (int i = 0; i < 20; i++) { c.Brightness.Value = 1 + i % 10; await Task.Delay(20); }
        c.Brightness.Value = 4;
        c.Dim.SelectedIndex = 6;
        c.HomeSimple.IsChecked = true;
        c.CallMute.IsChecked = true;
        c.Bluetooth.IsChecked = false;
        Check.Equal(0, s.Saves, "saves while changing");
        await Check.Eventually(() => s is { Brightness: 4, DimTimer: 6, HomeScreen: 1, CallSound: 2, BluetoothAtPowerUp: 0 }, "all arrived");
        await Check.Eventually(() => s.Saves == 1, "saved", 5000);
        int before = Commands(s).Length;
        c.HomeSimple.IsChecked = false;
        c.HomeSimple.IsChecked = true;
        await Task.Delay(300);
        Check.Equal(before, Commands(s).Length, "what is already so isn't sent");
        Check.Equal(1, s.Saves);
        await r.Window.RestoreBackupAsync();
        Check.True(s is { Brightness: 8, DimTimer: 2, HomeScreen: 0, CallSound: 1, BluetoothAtPowerUp: 1 } && c.Brightness.Value == 8 && c.HomeDetailed.IsChecked == true, "put back, and shown");
    });

    [Test] static Task TheWirelessModeIsAskedFirst() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabSettings);
        var (c, s) = (Card(r), r.Station!);
        c.WirelessRange.IsChecked = true;
        await Task.Delay(200);
        Check.True(s.WirelessMode == 0 && c.WirelessSpeed.IsChecked == true && c.WirelessAsk.IsVisible && c.WirelessText.Text.Contains("drop out"), "a warning, nothing sent");
        Click(c.WirelessNo);
        Check.True(!c.WirelessAsk.IsVisible && Commands(s).Length == 0, "cancelled");
        c.WirelessRange.IsChecked = true;
        Click(c.WirelessYes);
        await Check.Eventually(() => s.WirelessMode == 1 && c.WirelessRange.IsChecked == true && !c.WirelessAsk.IsVisible, "changed");
        c.WirelessSpeed.IsChecked = true;
        s.HeadsetOn = false;
        await r.Window.PollBatteryAsync();
        Check.True(!c.WirelessAsk.IsVisible && !c.WirelessRange.IsEnabled && c.HeadsetNote.IsVisible && c.HomeSimple.IsEnabled, "the question goes with the headset");
    });

    [Test] static Task EverythingOnTheCardHasANameAndTheQuestionTakesTheKeyboard() => WindowTests.Run("{}", r => r.Station!.LineOut = 2, async r =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabSettings);
        await Ui.Idle();
        var c = Card(r);
        c.WirelessRange.IsChecked = true;
        Check.True(c.MixPanel.IsVisible && c.WirelessAsk.IsVisible, "all of it is shown");
        AccessTests.CheckControls(r.Window, 20);
        Check.Equal<object>(c.WirelessYes, System.Windows.Input.FocusManager.GetFocusedElement(r.Window), "where the keyboard is");
    });

    [Test] static Task TheStreamMixIsShownWhenItIsUsed() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabSettings);
        var (c, s) = (Card(r), r.Station!);
        Check.True(!c.MixPanel.IsVisible, "not for speakers");
        c.LineStream.IsChecked = true;
        await Check.Eventually(() => s.LineOut == 2 && c.MixPanel.IsVisible, "shown");
        c.MixAux.Value = 20;
        c.MixMic.Value = 30;
        await Check.Eventually(() => string.Join(",", s.StreamMix) == "100,0,20,30", "sent: " + string.Join(",", s.StreamMix));
        await Check.Eventually(() => s.Saves == 1, "saved once", 5000);
    });

    [Test] static Task ChangesInTheBaseStationsMenuAreFollowed() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (c, s) = (Card(r), r.Station!);
        s.Brightness = 2; s.HomeScreen = 1; s.LineOut = 2; s.StreamMix = [5, 0, 6, 7];
        s.Push(0x85, 2);
        await Check.Eventually(() => c.Brightness.Value == 2 && c.HomeSimple.IsChecked == true && c.LineStream.IsChecked == true && c.MixMain.Value == 5, "shown");
        s.FailWrites = true;
        c.HomeDetailed.IsChecked = true;
        await Check.Eventually(() => r.Window.Notices.IsShown("write") && c.HomeSimple.IsChecked == true, "a change that doesn't arrive is said, and the control goes back");
        s.FailWrites = false;
        Check.Equal(0, Commands(s).Length, "commands");
    });

    [Test] static void TheChoiceIsKeptAndOldSettingsHaveNone()
    {
        Check.Equal(0, JsonSerializer.Deserialize<AppSettings>("""{"VolumeBridge":false}""")!.ScreenOffMinutes, "old settings: never");
        Check.Equal("0,5,10,30", string.Join(",", ScreenCare.Choices));
    }
}

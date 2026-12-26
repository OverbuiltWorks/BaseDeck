using System.IO;
using System.Windows;
using BaseDeck.Device;
using BaseDeck.Device.Models;
using BaseDeck.Eq;
using BaseDeck.Hid;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>The headsets that are only recognised and read.</summary>
internal static class ModelTests
{
    private static SimulatedHeadset H(ushort id, params string[] replies) => new(HeadsetModels.Find(id)!, replies);
    private static ReadOnlyHeadset Open(SimulatedHeadset h) => new HeadsetFinder(new SimulatedBus(h)).Open(h.Model)!;
    private static byte[] X(string hex) => Convert.FromHexString(hex.Replace(" ", ""));
    private static IEnumerable<HeadsetFamily> Families => HeadsetModels.All.Select(m => m.Family).Distinct();

    /// <summary>The questions that were written, without zeros at the end.</summary>
    private static string[] Asked(SimulatedHeadset h) => h.Written.Select(w => Convert.ToHexString(w).TrimEnd('0')).ToArray();
    private static int Count(SimulatedHeadset h, byte opcode) => h.Written.Count(w => w[1] == opcode);

    private static async Task With(SimulatedHeadset h, Func<ReadOnlyHeadset, Task> test, bool start = true)
    {
        using var r = Open(h);
        if (start) await r.StartAsync();
        await test(r);
    }

    /// <summary>The same model, but its status is asked for this often: nobody wants to wait a minute.</summary>
    private static SimulatedHeadset Impatient(SimulatedHeadset h, int pollMs)
    {
        var fast = new SimulatedHeadset(h.Model with { Family = h.Model.Family with { Poll = h.Model.Family.Poll == null ? null : TimeSpan.FromMilliseconds(pollMs) } });
        foreach (var (q, reply) in h.Replies) fast.Replies[q] = reply;
        return fast;
    }

    // ---- What is in the tables ------------------------------------------------------------------

    [Test] static void EveryProductIdIsInExactlyOneList()
    {
        var read = HeadsetModels.All.Select(m => m.Id).ToList();
        Check.Equal("", string.Join(",", read.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => $"{g.Key:X4}")), "twice in the table");
        Check.Equal("", string.Join(",", read.Where(HeadsetIds.LeftAlone.ContainsKey).Select(i => $"{i:X4}")), "read and left alone");
        Check.Equal("", string.Join(",", NovaProDevice.ProductIds.Where(i => read.Contains(i) || HeadsetIds.LeftAlone.ContainsKey(i)).Select(i => $"{i:X4}")), "the wireless base is neither");
        ushort[] wanted = [0x12CB, 0x12CD, 0x12FA, 0x2244, 0x2270, 0x2290, 0x2202, 0x2206, 0x220A, 0x223A, 0x227A, 0x227E, 0x229E, 0x2298, 0x22A1, 0x22A5, 0x22A7, 0x22A9, 0x22AB, 0x22AD, 0x2258,
            0x2232, 0x2253, 0x2264, 0x2269, 0x226D, 0x12EC];
        Check.True(wanted.SequenceEqual(read), "the models, in the order they are preferred");
        Check.True(new ushort[] { 0x2246, 0x2247, 0x2272, 0x2292, 0x2293, 0x12CC, 0x2203, 0x2291, 0x2200, 0x227C, 0x22A4 }.All(HeadsetIds.LeftAlone.ContainsKey), "left alone");
    }

    [Test] static void OnlyKnownQuestionsMayBeAsked()
    {
        string Questions(ushort id) => string.Join(" ", HeadsetModels.Find(id)!.Family.Queries.Select(q => Convert.ToHexString(q.Payload)));
        Check.Equal("20 80 10", Questions(0x12CB), "Nova Pro wired");
        Check.Equal("B0 20 80 10", Questions(0x2270), "Elite");
        Check.Equal("B0 20 80 10", Questions(0x2290), "Omni");
        Check.Equal("B0", Questions(0x2206), "Nova 7");
        Check.Equal("B0 20 A0 3200 A600", Questions(0x22A1), "Nova 7, second generation");
        Check.Equal("B0", Questions(0x2258), "Nova 7X white");
        Check.Equal("B0 20 A0", Questions(0x2232), "Nova 5");
        Check.Equal("B0 20 A0 52", Questions(0x226D), "Nova 3 Wireless");
        Check.Equal("", Questions(0x12EC), "Nova 3 wired");
    }

    /// <summary>Resets, bootloaders, firmware and file commands, serial numbers: in no list, not even among the commands for later.</summary>
    [Test] static void DangerousCommandsAreInNoList()
    {
        foreach (var f in Families)
        {
            bool elite = f.Report == 0x01, onBase = f.Report != 0;
            byte[] never = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x12, 0x14, 0x41, 0x42, 0x44, 0x84, 0x93, 0xA2, 0xA4, 0xA8, 0xAA, 0xAB, 0xB1, 0xC4, .. Enumerable.Range(0xF0, 16).Select(i => (byte)i)];
            var eq = f.EncodeEq?.Invoke("x", HardwareEq.AsBands(new double[10])).Select(m => m.Payload[0]) ?? [];
            foreach (var op in f.Queries.Select(q => q.Opcode).Concat(f.AllCommands.Select(c => c.Opcode)).Concat(eq))
            {
                Check.True(!never.Contains(op), $"{f.Name}: {op:X2}");
                Check.True(onBase || op is not (0x43 or 0x83 or 0xC3), $"{f.Name}: {op:X2} is a file command on a dongle");
            }
            Check.True(!f.AllCommands.Any(c => c.Opcode == 0x25), $"{f.Name}: the volume is never written, 0 is the loudest");
            Check.True(!elite || !f.AllCommands.Any(c => c.Opcode is 0x2E or 0xC3), $"{f.Name}: not confirmed on this one");
        }
        var wired = HeadsetModels.Find(0x12CB)!.Family;
        foreach (byte op in new byte[] { 0x25, 0xB0, 0xB2, 0xB3, 0xB7, 0xB8, 0xB9, 0xBD, 0xBF, 0xC1, 0xC3 })
            Check.True(!wired.MayAsk([op]) && !wired.AllCommands.Any(c => c.Opcode == op), $"{op:X2} isn't for the wired Nova Pro");
        Check.True(!HeadsetModels.Find(0x2232)!.Family.IsWrite([0x27]), "27 needs a value on the Nova 5");
    }

    [Test] static void NobodyHasTestedACommandYet()
    {
        foreach (var f in Families) Check.True(!f.OwnerHasTested, f.Name + " is only read");
    }

    // ---- What is never touched ------------------------------------------------------------------

    [Test] static async Task DevicesToBeLeftAloneAreNeverOpened()
    {
        var bus = new SimulatedBus();
        foreach (var id in HeadsetIds.LeftAlone.Keys) bus.Add(id);
        bus.OtherPaths.Add(@"\\?\hid#vid_1038&something#1#"); // no product id: not known what it is
        var finder = new HeadsetFinder(bus);
        var seen = finder.Look();
        Check.True(!seen.Station && seen.Models.Count == 0 && seen.LeftAlone.Count == 5, "nothing to read");
        foreach (var m in HeadsetModels.All) Check.True(finder.Open(m) == null, $"{m.Name} isn't there");
        Check.Equal(0, HeadsetIds.Enumerate(bus, 0x1038).Count, "enumerating finds none");
        Check.Equal(0, bus.Touched.Count, "devices opened");

        // Even if one got into the table by mistake.
        var boot = new SimulatedHeadset(new HeadsetModel(0x2203, "Bootloader", HeadsetModels.Find(0x2202)!.Family), "B0 03 03 03 64 64");
        bus.Headsets.Add(boot);
        Check.True(finder.Open(boot.Model) == null, "refused");
        using var forced = new ReadOnlyHeadset(boot.Model, boot.Open(boot.Info(boot.Paths[0])!), null);
        await Check.ThrowsAsync<InvalidOperationException>(() => forced.SendAsync([0xB0]), "refused");
        Check.True(bus.Touched.IsEmpty && boot.Written.IsEmpty, "nothing opened or sent");
    }

    [Test] static void EnumeratingSomeIdsTouchesNoOthers()
    {
        var bus = new SimulatedBus(H(0x2206), H(0x2232));
        Check.Equal(0, HeadsetIds.Enumerate(bus, 0x1038, NovaProDevice.ProductIds).Count);
        Check.True(bus.Touched.IsEmpty, "looking for the wireless base doesn't open a Nova 5");
        Check.True(HeadsetIds.Enumerate(bus, 0x1038).Count == 4, "everything");
        Check.Equal((ushort?)0x12E0, HeadsetIds.FromPath(@"\\?\hid#vid_1038&pid_12E0&mi_04&col01#a&2ee5fa32&0&0000#{guid}"));
        Check.True(HeadsetIds.FromPath("pid_12") == null && HeadsetIds.FromPath("pid_xyzw&") == null && HeadsetIds.FromPath("") == null, "odd paths");
    }

    [Test] static async Task EveryCommandIsRefused()
    {
        foreach (var (name, create) in SimulatedHeadset.Demos)
        {
            var h = create();
            await With(h, async r =>
            {
                var f = h.Model.Family;
                foreach (var c in f.AllCommands)
                {
                    foreach (var pick in new Func<int[], int>[] { a => a[0], a => a[^1] })
                    {
                        var payload = c.Encode(c.Args.Select(pick).ToArray());
                        if (f.MayAsk(payload)) continue;
                        await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync(payload), "refused");
                    }
                }
                foreach (var m in f.EncodeEq?.Invoke("Mine", HardwareEq.AsBands(new double[10])) ?? []) await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync(m.Payload), "refused");
                for (int op = 0; op < 256; op++)
                    if (!f.MayAsk([(byte)op])) await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync([(byte)op]), "refused");
                await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync([0xB0, 1]), "refused");
                await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync([]), "refused");
            }, start: false);
            Check.Equal(0, h.Written.Count, name + ": reports sent");
        }
    }

    [Test] static async Task OnlyQuestionsAreSentAndInTheRightForm()
    {
        foreach (var (name, create) in SimulatedHeadset.Demos)
        {
            var h = create();
            await With(h, async r => { Check.True(r.Answered, name + " answered"); await r.ReadAsync(all: true); });
            var f = h.Model.Family;
            foreach (var w in h.Written)
                Check.True(w.Length == f.Length && w[0] == f.Report && f.Queries.Any(q => w.AsSpan(1).StartsWith(q.Payload) && !w.AsSpan(1 + q.Payload.Length).ContainsAnyExcept((byte)0)), $"{name}: {Convert.ToHexString(w)}");
        }
    }

    // ---- What the replies mean -------------------------------------------------------------------

    private static string Told(ReadOnlyHeadset r) => string.Join("; ", r.Summary(r.Reading).Select(x => $"{x.Label}: {x.Text}"));

    [Test] static async Task RepliesOfRealHeadsetsAreReadRight()
    {
        async Task Expect(SimulatedHeadset h, params string[] expected) => await With(h, r =>
        {
            foreach (var e in expected) Check.True(("; " + Told(r) + ";").Contains("; " + e + ";"), $"{h.Model.Name}: \"{e}\" in \"{Told(r)}\"");
            return Task.CompletedTask;
        });
        await Expect(H(0x2206, "B0 03 03 03 64 64 00 00 00 2E 30 30"), "Connection: Connected", "Battery: about 75%", "Game/chat dial: In the middle");
        await Expect(H(0x2202, "B0 03 00 01 64 32"), "Battery: nearly empty, charging", "Game/chat dial: Game 100%, chat 50%");
        await Expect(H(0x22A1, "B0 03 64 03 63 64 00 00 01 00"), "Battery: 100%", "Game/chat dial: Game 99%, chat 100%", "Microphone: On", "In a Bluetooth call: Game sound gets quieter");
        await Expect(H(0x227E, "B0 03 00 03 64 64 00 00 00 01"), "Battery: 0%", "Microphone: Muted");
        await Expect(H(0x2232, "B0 03 03 2F 03 00"), "Battery: 47%");
        await Expect(H(0x2253, "B0 03 02 42 01 64"), "Battery: 66%, charging", "Game/chat dial: Game 100%, chat 0%");
        await Expect(H(0x2253, "B0 03 02 44 03 64"), "Battery: 68%");
        await Expect(H(0x226D, "B0 03 02 47 03 64 64"), "Battery: 71%");
        await Expect(H(0x2258, "B0 03 03 03 64 64"), "Connection: Connected", "Battery: unknown");
        await Expect(H(0x2270, "b0 00 00 01 00 37 64 09 00 00 01 05 00 08 08 03"), "Battery: 55%", "Spare battery: 100%", "Noise control: Off", "Transparency level: 9 of 10", "Turns off when idle: After 30 minutes", "Mute light: 1 of 10");
        await Expect(H(0x2244, "b0 00 00 01 00 5f 5c 01 01 02 0a 05 00 08 08 03"), "Battery: 95%", "Spare battery: 92%", "Microphone: Muted", "Noise control: Noise canceling");
        await Expect(H(0x2290, "b0 00 00 01 00 3f 62 08 01 02 0a 05 00 08 08 03"), "Battery: 63%", "Spare battery: 98%");
        await Expect(SimulatedHeadset.Demo("prowired"), "Connection: Connected", "Volume: 50%", "Output gain: High", "Microphone volume: 10 of 10", "Sidetone: Medium", "Line out: Speakers", "Game/chat dial: Game 100%, chat 91%", "EQ: Flat");
        await Expect(SimulatedHeadset.Demo("nova3wireless"), "Microphone volume: 10 of 15", "Sidetone: 5 of 10", "Volume limiter: On", "Turns off when idle: After 30 minutes");
        await Expect(H(0x12EC), "Connection: Connected");
        Check.True(!Told(Open(H(0x12EC))).Contains("Battery"), "a cable has no battery");
    }

    [Test] static async Task CurvesAndFirmwareAreReadRight()
    {
        await With(SimulatedHeadset.Demo("nova7gen2"), r =>
        {
            Check.Equal("Flat", r.Reading.EqName);
            Check.True(r.Reading.Eq!.Select(b => b.Frequency).SequenceEqual(HardwareEq.Frequencies) && r.Reading.Eq!.All(b => b is { Gain: 0, Q: 1.414, Enabled: true, Type: FilterType.Peaking }), "flat");
            return Task.CompletedTask;
        });
        await With(SimulatedHeadset.Demo("nova3wireless"), r => { Check.Near(31, r.Reading.Eq![0].Frequency, 0.001); Check.Near(1.41, r.Reading.Eq[9].Q, 0.001); return Task.CompletedTask; });
        await With(SimulatedHeadset.Demo("nova5"), r => { Check.Near(-5, r.Reading.Eq![0].Gain, 0.001); Check.Near(6, r.Reading.Eq[7].Gain, 0.001); return Task.CompletedTask; });
        await With(SimulatedHeadset.Demo("prowired"), r => { Check.Equal("02.04.00 · 01.10.08 · 00.28.00", r.Reading.Firmware); return Task.CompletedTask; });
        await With(SimulatedHeadset.Demo("elite"), r => { Check.Equal("0001.025.000", r.Reading.Firmware); Check.Near(3, r.Reading.Eq![0].Gain, 0.001); return Task.CompletedTask; });
        await With(SimulatedHeadset.Demo("omni"), r => { Check.Equal("1.32.0", r.Reading.Firmware); return Task.CompletedTask; });
        // Another preset than Custom or Flat: its name, but not the curve of the Custom slot, which isn't playing.
        var bass = SimulatedHeadset.Demo("prowired");
        var d = (byte[])bass.Replies["20"].Clone();
        d[5] = 1;
        bass.Answer(d);
        await With(bass, r => { Check.True(r.Reading.EqName == "Bass Boost" && r.Reading.Eq == null, "no wrong curve"); return Task.CompletedTask; });
    }

    [Test] static async Task ABatteryLevelOfAHeadsetThatIsOffIsNotBelieved()
    {
        foreach (var (id, reply) in new (ushort, string)[] { (0x22A1, "B0 02 35 00 64 64 00 00 01"), (0x2253, "B0 02 02 0C 03 64"), (0x2232, "B0 02 02 0E 03"), (0x2206, "B0 02 03 03 64 64"), (0x2270, "b0 00 00 01 00 37 64 09 00 00 01 05 00 04 01 03") })
        {
            var h = H(id, reply);
            await With(h, r =>
            {
                Check.True(r.Reading is { Link: HeadsetLink.Off, Battery: null, Power: null, MicMuted: null, Mix: null }, $"{id:X4} is off and nothing more: {Told(r)}");
                Check.Equal("Headset is off", r.LinkText(r.Reading));
                return Task.CompletedTask;
            });
            Check.True(Asked(h).All(a => !a.StartsWith("00A0") && !a.StartsWith("0032")), "settings aren't asked of a headset that is off");
        }
        await With(H(0x22A1, "B0 00 35 00 64 64 00 00 01"), r => { Check.Equal("No headset paired", r.LinkText(r.Reading)); return Task.CompletedTask; });
    }

    [Test] static async Task RepliesOutOfRangeAreNotBelieved()
    {
        foreach (var (id, reply) in new (ushort, string)[]
        {
            (0x2206, "B0 04 03 03 64 64"), (0x2206, "B0 03 05 03 64 64"), (0x2206, "B0 03 03 04 64 64"), (0x2206, "B0 03 03 03 65 64"), (0x22A1, "B0 03 65 03 64 64"), (0x2232, "B0 03 03 65 03"),
            (0x226D, "B0 03 02 FF 03"), (0x2270, "b0 00 00 01 00 65 64 09 00 00 01 05 00 08 08 03"), (0x2270, "b0 00 00 01 00 37 64 09 00 00 01 05 00 03 08 03"), (0x2270, "b0 00 00 01 00 37 64 09 00 03 01 05 00 08 08 03"),
            (0x12CB, "20 00 39 02 00 00 14 14 14 14 14 14 14 14 14 14 0a 02 01 64 5b 64 00 64 64"), (0x12CB, "20 00 1c 02 00 00 14 14 14 29 14 14 14 14 14 14 0a 02 01 64 5b 64 00 64 64"), (0x12CB, "20"),
        })
            await With(H(id, reply), r =>
            {
                Check.True(!r.Answered && r.Odd != null && r.Reading.Battery == null, $"{id:X4} {reply}: {Told(r)}");
                Check.Equal("Answers unclear", r.LinkText(r.Reading));
                return Task.CompletedTask;
            });

        // Once read, a garbled reply changes nothing; and one is asked again at once.
        var h = H(0x22A1, "B0 03 40 03 64 64 00 00 00 00");
        await With(h, async r =>
        {
            int n = 0;
            h.Corrupt = d => { if (n++ == 0) d[2] = 0xEE; return d; };
            h.Answer("B0 03 41 03 64 64 00 00 00 00");
            Check.True(await r.ReadAsync(false), "the second answer counts");
            Check.Equal(0x41, r.Reading.Battery);
            h.Corrupt = d => { new Random(1).NextBytes(d.AsSpan(1)); return d; };
            Check.True(!await r.ReadAsync(false) && r.Reading.Battery == 0x41, "what was known stays");
        });
    }

    [Test] static void NoReplyOrEventCanBreakTheDecoder()
    {
        var random = new Random(7);
        foreach (var m in HeadsetModels.All)
        {
            var r = new HeadsetReading { Link = HeadsetLink.On };
            for (int i = 0; i < 4000; i++)
            {
                var d = new byte[random.Next(4, 200)];
                random.NextBytes(d);
                if (i % 2 == 0) for (int j = 1; j < d.Length; j++) d[j] = (byte)(d[j] % 11);
                foreach (var q in m.Family.Queries.Where(q => d.Length >= q.MinLength)) { d[0] = q.Opcode; q.Decode(m, d, r with { }); }
                var copy = r with { };
                if (m.Family.Event?.Invoke(m, d, copy) == After.Show) Check.True(copy.Battery is null or (>= 0 and <= 100), "battery");
                foreach (var (label, text) in m.Rows(copy)) Check.True(label.Length > 0 && text.Length > 0, "said");
            }
        }
    }

    // ---- Listening ------------------------------------------------------------------------------

    [Test] static async Task EventsAreShownWithoutAsking()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            int asked = h.Written.Count, changes = 0;
            r.Changed += () => changes++;
            h.Push(0xB7, 0x50);
            await Check.Eventually(() => r.Reading.Battery == 80, "battery");
            h.Push(0xBB, 1);
            await Check.Eventually(() => r.Reading.Power == HeadsetPower.Charging, "charging");
            h.Push(0xBB, 3);
            await Check.Eventually(() => r.Reading.Power == HeadsetPower.OnBattery, "on battery");
            Check.True(changes == 3 && h.Written.Count == asked, "nothing was asked");
            h.Push(0xB9, 2, 2);
            await Check.Eventually(() => r.Reading is { Link: HeadsetLink.Off, Battery: null, Eq: null }, "off");
            h.Push(0xB9, 3, 2);
            await Check.Eventually(() => r.Reading is { Link: HeadsetLink.On, Battery: 47, Eq: not null }, "read again when it is back", 6000);
        });
        var g = SimulatedHeadset.Demo("nova7gen2");
        await With(g, async r =>
        {
            g.Push(0x52, 0, 1); await Check.Eventually(() => r.Reading.MicMuted == true, "muted");
            g.Push(0x45, 100, 20); await Check.Eventually(() => r.Reading.Mix == (100, 20), "dial");
            g.Push(0x39, 3); await Check.Eventually(() => Told(r).Contains("Sidetone: High"), "sidetone changed elsewhere");
            g.Push(0x45, 200, 20); g.Push(0xB7, 101); g.Push(0x39, 9); g.Push(0xEE, 1);
            await Task.Delay(100);
            Check.True(r.Reading is { Mix: (100, 20), Battery: 100 } && Told(r).Contains("Sidetone: High"), "nonsense ignored");
        });
        var e = SimulatedHeadset.Demo("elite");
        await With(e, async r =>
        {
            e.Push(0x25, 0); await Check.Eventually(() => Told(r).Contains("Volume: 100%"), "volume, where 0 is the loudest");
            e.Push(0xB7, 40, 0, 8); await Check.Eventually(() => r.Reading is { Battery: 40, Spare: null }, "battery, and the spare taken out");
            e.Push(0xBB, 1); await Check.Eventually(() => r.Reading.MicMuted == true, "muted");
            e.Push(0x38, 0, 3); await Check.Eventually(() => Told(r).Contains("Sidetone: Off"), "sidetone");
        });
        var three = SimulatedHeadset.Demo("nova3wireless");
        await With(three, async r =>
        {
            // Where the level is in its battery event isn't certain: it is asked for instead.
            three.Answer("B0 03 02 30 03 64 64");
            three.Push(0xB7, 0, 99);
            await Check.Eventually(() => r.Reading.Battery == 48, "asked", 5000);
        });
    }

    [Test] static async Task AStormOfEventsAsksOnce()
    {
        var h = SimulatedHeadset.Demo("nova3wireless");
        await With(h, async r =>
        {
            int before = Count(h, 0xB0);
            for (int i = 0; i < 200; i++) h.Push(0xB7, (byte)i);
            await Task.Delay(1500);
            Check.Equal(before + 1, Count(h, 0xB0), "questions");
        });
    }

    [Test] static async Task TheNova5IsNeverPolled()
    {
        foreach (var m in HeadsetModels.All)
        {
            bool five = m.Family.Name == "Nova 5";
            Check.True(five || m.Family.Queries.Length == 0 ? m.Family.Poll == null : m.Family.Poll is { TotalSeconds: >= 30 and <= 60 }, $"{m.Name}: how often");
        }
        var h = Impatient(SimulatedHeadset.Demo("nova5"), 100);
        var other = Impatient(SimulatedHeadset.Demo("nova7"), 100);
        await With(h, _ => With(other, async _ =>
        {
            int before = h.Written.Count;
            await Task.Delay(1200);
            Check.Equal(before, h.Written.Count, "questions to the Nova 5");
            Check.True(Count(other, 0xB0) >= 5, "the Nova 7 is asked now and then");
        }));
    }

    [Test] static async Task AnswersToGgAreUsedInsteadOfAsking()
    {
        var h = Impatient(SimulatedHeadset.Demo("nova7gen2"), 600);
        await With(h, async r =>
        {
            int before = h.Written.Count;
            for (int i = 0; i < 12; i++) { h.PushReply(X("B0 03 2A 03 64 64 00 00 00 00")); await Task.Delay(150); }
            Check.Equal(before, h.Written.Count, "no question of our own");
            Check.Equal(42, r.Reading.Battery);
        });
    }

    [Test] static async Task LateDoubledAndUnaskedRepliesDoNoHarm()
    {
        var h = SimulatedHeadset.Demo("elite");
        h.Copies = 2;
        h.ReplyDelayMs = 150;
        await With(h, async r =>
        {
            Check.True(r.Reading is { Battery: 55, Firmware: not null }, "read");
            h.PushReply(X("b0 00 00 01 00 20 64 09 00 00 01 05 00 08 08 03"));
            h.PushReply(X("10 00")); h.PushReply(X("77 01"));
            await Check.Eventually(() => r.Reading.Battery == 32, "an unasked status counts");
            Check.Equal("0001.025.000", r.Reading.Firmware);
        });
        var slow = SimulatedHeadset.Demo("nova7");
        slow.ReplyDelayMs = 900; // later than anyone waits
        await With(slow, async r => await Check.Eventually(() => r.Reading.Battery == 75, "late, but still true"));
    }

    [Test] static async Task TheLongReplyOfAnEliteIsReadInEitherForm()
    {
        foreach (bool withId in new[] { false, true })
        {
            var h = SimulatedHeadset.Demo("elite");
            h.FeatureStartsWithReportId = withId;
            await With(h, r => { Check.True(Told(r).Contains("Volume: 70%") && r.Reading.Eq![1].Frequency == 64, "sound settings"); return Task.CompletedTask; });
        }
        var no = SimulatedHeadset.Demo("omni");
        no.FeatureFails = true;
        await With(no, r => { Check.True(r.Reading is { Battery: 63, Eq: null } && !Told(r).Contains("Volume"), "the rest is still shown"); return Task.CompletedTask; });
        Check.True(Asked(no).Count(a => a == "012") == 2, "asked twice, then left");
    }

    [Test] static async Task UnpluggingAndSilenceAreNoticed()
    {
        var h = SimulatedHeadset.Demo("nova7");
        await With(h, async r =>
        {
            int gone = 0;
            r.Disconnected += () => gone++;
            h.Unplug();
            await Check.Eventually(() => gone == 1, "unplugged");
            await Task.Delay(100);
            Check.Equal(1, gone, "said once");
        });
        var dead = Impatient(SimulatedHeadset.Demo("nova7"), 50);
        await With(dead, async r =>
        {
            bool gone = false;
            r.Disconnected += () => gone = true;
            dead.Replies.Clear();
            await Check.Eventually(() => gone, "three silent rounds", 8000);
        });
        // One that never said anything isn't "gone": it stays, and is listened to.
        var mute = Impatient(H(0x2206), 50);
        await With(mute, async r =>
        {
            bool gone = false;
            r.Disconnected += () => gone = true;
            await Task.Delay(500);
            Check.True(!gone && !r.Answered && r.LinkText(r.Reading) == "Not answering", "not answering");
        });
    }

    // ---- Finding --------------------------------------------------------------------------------

    [Test] static void TheRightPartOfTheRightDeviceIsOpened()
    {
        var seven = SimulatedHeadset.Demo("nova7");
        var bus = new SimulatedBus(SimulatedHeadset.Demo("nova3"), SimulatedHeadset.Demo("nova5"), seven);
        bus.Add(0x2204); // a headset on its charging cable beside its dongle is normal
        var finder = new HeadsetFinder(bus);
        var seen = finder.Look();
        Check.True(seen.Models.Select(m => m.Id).SequenceEqual(new ushort[] { 0x2206, 0x2232, 0x12EC }), "in order of preference");
        Check.True(bus.Touched.IsEmpty, "looking opens nothing");
        using (finder.Open(seen.Models[0])) { }
        Check.True(bus.Touched.All(p => p.Contains("pid_2206")), "only that one");
        using (var nova3 = finder.Open(seen.Models[2])!) Check.True(nova3.Answered && bus.Touched.All(p => !p.Contains("pid_12ec")), "the wired Nova 3 isn't even opened");
        bus.OtherPaths.Add(@"\\?\hid#vid_1038&pid_12e5&mi_04&col01#7&1&0&0000#");
        Check.True(finder.Look().Station, "the wireless base");

        // A device that looks different isn't asked anything.
        var odd = new SimulatedHeadset(seven.Model with { Family = seven.Model.Family with { Length = 64 } });
        bool refused = false;
        try { new HeadsetFinder(new SimulatedBus(odd)).Open(seven.Model); } catch (StationUnavailableException) { refused = true; }
        Check.True(refused && odd.Written.IsEmpty, "another report length");
    }

    // ---- Commands for later ----------------------------------------------------------------------

    [Test] static void CommandsAreEncodedAsDocumented()
    {
        string Encode(ushort id, byte opcode, params int[] v) => Convert.ToHexString(HeadsetModels.Find(id)!.Family.AllCommands.First(c => c.Opcode == opcode && c.Args.Length == v.Length).Encode(v));
        bool Bad(ushort id, byte opcode, params int[] v) { try { Encode(id, opcode, v); return false; } catch (ArgumentOutOfRangeException) { return true; } }
        Check.Equal("3707", Encode(0x2206, 0x37, 7));
        Check.Equal("A31E", Encode(0x2206, 0xA3, 30));
        Check.Equal("AE0A", Encode(0x2232, 0xAE, 10));
        Check.Equal("370A", Encode(0x12CB, 0x37, 10));
        Check.Equal("380103", Encode(0x2270, 0x38, 1, 3));
        Check.Equal("3C100103", Encode(0x2270, 0x3C, 0x10, 1, 3));
        Check.Equal("3C0103", Encode(0x2290, 0x3C, 1, 3));
        Check.Equal("4764640032", Encode(0x2270, 0x47, 100, 100, 0, 50));
        Check.Equal("4764000032", Encode(0x12CB, 0x47, 100, 0, 0, 50));
        Check.Equal("09", Encode(0x2206, 0x09));
        Check.Equal("33" + string.Concat(Enumerable.Repeat("14", 6)), Encode(0x12EC, 0x33, 20, 20, 20, 20, 20, 20));
        Check.True(Bad(0x2206, 0x37, 8) && Bad(0x2206, 0xA3, 20) && Bad(0x2232, 0xAE, 3) && Bad(0x12CB, 0x37, 0) && Bad(0x2270, 0x38, 1, 0) && Bad(0x2270, 0x47, 100, 50, 0, 0) &&
                   Bad(0x12EC, 0x33, 7, 20, 20, 20, 20, 20) && Bad(0x2206, 0x39, -1), "out of range");
        var elite = HeadsetModels.Find(0x2270)!.Family;
        Check.True(!elite.AllCommands.Any(c => c.Opcode == 0x09) && !HeadsetModels.Find(0x2290)!.Family.AllCommands.Any(c => c.Opcode == 0x39), "what only one of the two has");
        Check.True(HeadsetModels.Find(0x2258)!.Family.AllCommands.Count() == 0, "none for the one that isn't understood");
        Check.True(elite.IsWrite([0x27, 1]) && !elite.IsWrite([0x27, 2]) && !elite.IsWrite([0x27]) && !elite.IsWrite([0x27, 1, 0]) && !elite.IsWrite([]), "recognised");
    }

    [Test] static void CurvesAreEncodedAsDocumented()
    {
        var bands = HardwareEq.AsBands([12, -12, 0, 0, 0, 0, 0, 0, 0, 0]).Select(b => b with { }).ToArray();
        var gen2 = HeadsetModels.Find(0x22A1)!.Family.EncodeEq!("Mine", bands);
        Check.Equal("A7,33,27", string.Join(",", gen2.Select(m => $"{m.Payload[0]:X2}")));
        Check.True(gen2[0].Payload.AsSpan(1, 6).SequenceEqual(X("00 01 4D 69 6E 65")) && gen2[0].Payload.Length <= 64 && gen2[0].ThenWaitMs == 30, "name");
        Check.True(gen2[1].Payload.AsSpan(0, 14).SequenceEqual(X("33 00 20 00 01 78 86 05 40 00 01 88 86 05")) && gen2[1].Payload.Length == 62, "bands");
        var three = HeadsetModels.Find(0x226D)!.Family.EncodeEq!("Mine", bands);
        Check.True(three[0].Payload[0] == 0xA5 && three[0].ThenWaitMs == 600 && three[1].Payload.AsSpan(0, 7).SequenceEqual(X("33 20 00 01 78 86 05")) && three[1].Payload.Length == 61, "Nova 3 Wireless");
        var elite = HeadsetModels.Find(0x2270)!.Family.EncodeEq!("Mine", bands).Single();
        Check.True(elite.Feature && elite.Payload.Length == 1 + 1 + 6 + 61 + 60 && elite.Payload.AsSpan(0, 12).SequenceEqual(X("1B 04 43 55 53 54 4F 4D 4D 69 6E 65")), "Elite, only its Custom slot");

        var five = HeadsetModels.Find(0x2232)!.Family;
        bool refused = false;
        try { five.EncodeEq!("Mine", bands); } catch (ArgumentOutOfRangeException) { refused = true; }
        Check.True(refused, "12 dB is too much for a Nova 5");
        var small = five.EncodeEq!("Mine", HardwareEq.AsBands([-5, 6, 0, 0, 0, 0, 0, 0, 0, 0]));
        Check.True(small[1].Payload[4] == 0x0A && small[1].Payload[10] == 0x20 && small[1].Payload[16] == 20, "flat is 20 there, not 0");
        foreach (var f in new EqFormat[] { new(true, 1, 5), new(false, 0, 6) })
        {
            var mixed = bands.Select((b, i) => b with { Gain = i - 4.5, Type = (FilterType)(i % 2), Enabled = i != 3 }).ToArray();
            var back = f.Decode(f.Encode(mixed))!;
            for (int i = 0; i < 10; i++) Check.True(back[i].Enabled == (i != 3) && Math.Abs(back[i].Gain - mixed[i].Gain) < 0.01 && back[i].Type == mixed[i].Type, $"band {i} comes back");
            var bad = f.Encode(mixed); bad[0] = 5; bad[1] = 0;
            Check.True(f.Decode(bad) == null && f.Decode(new byte[60]) == null && f.Decode(new byte[10]) == null, "not a curve");
        }
    }

    // ---- Test report ----------------------------------------------------------------------------

    [Test] static async Task TheTestReportHoldsWhatIsNeededAndNothingPersonal()
    {
        foreach (var (name, create) in SimulatedHeadset.Demos)
        {
            var h = create();
            await With(h, r =>
            {
                var t = r.Report("9.9", false, ["Arctis Nova 5 (2232)"]);
                Check.True(t.Contains(h.Model.Name) && t.Contains($"1038:{h.Model.Id:X4}") && t.Contains("BaseDeck 9.9") && t.Contains("Also plugged in: Arctis Nova 5"), name);
                foreach (var q in h.Model.Family.Queries) Check.True(t.Contains(q.What + ": understood"), $"{name}: {q.What}\n{t}");
                Check.True(!t.Contains("hid#") && !t.Contains(Environment.UserName) && !t.Contains(Environment.MachineName), "nothing about the PC");
                return Task.CompletedTask;
            });
        }
        // This headset sends leftovers of an earlier reply along; they could be anything.
        await With(SimulatedHeadset.Demo("nova7"), r => { Check.True(r.Report("1", null, []).Contains("B0 03 03 03 64 64\r\n"), "no leftovers"); return Task.CompletedTask; });
        var g = SimulatedHeadset.Demo("nova7gen2");
        g.Answer([0xA6, 0, 1, .. "Name of my dog"u8, .. new byte[40]]);
        await With(g, async r =>
        {
            g.Push(0xB7, 0x50);
            await Check.Eventually(() => r.Reading.Battery == 80, "event");
            Check.True(r.Reading.EqName == "Name of my dog" && Told(r).Contains("owner's own"), "shown in the window, not in the report");
            var t = r.Report("1", null, []);
            Check.True(!t.Contains("dog") && !t.Contains("64 6F 67") && t.Contains("the name is left out"), "own name left out");
            Check.True(t.Contains("B7 50") && t.Contains("B0 03 64 03 63 64 00 00 01"), "events and replies as they came");
        });
        await With(H(0x2206, "B0 03 05 03 64 64"), r => { Check.True(r.Report("1", true, []).Contains("NOT understood (battery 5 of 4)"), "what is wrong"); return Task.CompletedTask; });
        await With(H(0x22A1, "B0 02 35 00 64 64"), r => { Check.True(r.Report("1", true, []).Contains("not asked, the headset is off"), "off"); return Task.CompletedTask; });
    }

    // ---- In the window ---------------------------------------------------------------------------

    private static Task Window(Action<WindowTests.Rig> setup, Func<WindowTests.Rig, SimulatedBus, Task> test, params SimulatedHeadset[] headsets) =>
        WindowTests.Run("{}", r => { r.Station = null; r.Bus = new SimulatedBus(headsets); setup(r); }, r => test(r, r.Bus!));

    private static string PageText(MainWindow w, System.Windows.DependencyObject? page = null)
    {
        w.UpdateLayout(); // a page that was just switched to has no contents before that
        return string.Join("\n", Texts(page ?? w.PageModel));
    }
    private static IEnumerable<string> Texts(DependencyObject o)
    {
        if (o is UIElement { Visibility: not Visibility.Visible }) yield break;
        if (o is System.Windows.Controls.TextBlock t) yield return t.Text;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
            foreach (var s in Texts(System.Windows.Media.VisualTreeHelper.GetChild(o, i))) yield return s;
    }

    [Test] static async Task EveryFamilyIsShownInTheWindow()
    {
        foreach (var (name, expected, tray) in new[]
        {
            ("prowired", "Arctis Nova Pro (wired)", "Arctis Nova Pro (wired)\nConnected"), ("elite", "Battery 55%", "Arctis Nova Elite\nBattery 55% · spare 100%"),
            ("omni", "Battery 63%", "Arctis Nova Pro Omni\nBattery 63% · spare 98%\nMic muted"), ("nova7", "Battery about 75%", "Arctis Nova 7X\nBattery about 75%"),
            ("nova7gen2", "Battery 100%", "Arctis Nova 7\nBattery 100%"), ("nova7white", "Battery unknown", "Arctis Nova 7X (white)\nBattery unknown"), ("nova5", "Battery 47%", "Arctis Nova 5\nBattery 47%"),
            ("nova5x", "Battery 66%, charging", "Arctis Nova 5X\nBattery 66%, charging"), ("nova3wireless", "Battery 71%", "Arctis Nova 3X Wireless\nBattery 71%"), ("nova3", "Arctis Nova 3 (wired)", "Arctis Nova 3 (wired)\nConnected"),
        })
        {
            var h = SimulatedHeadset.Demo(name);
            await Window(_ => { }, async (r, _) =>
            {
                await r.Connected();
                await Ui.Idle(100);
                var w = r.Window;
                Check.True(w.PageModel.IsVisible && !w.PageHeadset.IsVisible, "its own page");
                var text = PageText(w);
                Check.True(text.Contains(h.Model.Name) && text.Contains(expected) && text.Contains("only reads from this headset until an owner tests write commands on real hardware"), $"{name}: {text}");
                Check.Equal(tray, w.TrayText());
                Check.True(w.TrayText().Length < 128, "fits the tooltip");
                Check.Equal(h.Model.Family.Wireless, w.BatteryPill.Visibility == Visibility.Visible, "battery at the top");
                w.ShowPage(w.TabSettings);
                await Ui.Idle();
                Check.True(!w.PageModel.IsVisible && !w.BridgeCard.IsVisible && !w.BackupCard.IsVisible && w.PageSettings.IsVisible, "settings without what doesn't apply");
                w.ShowPage(w.TabHeadset);
                Check.True(w.PageModel.Visibility == Visibility.Visible, "and back");
                var fly = w.ModelFlyout(h.Model);
                Check.True(fly.Title == h.Model.Name && fly.Status == "Connected" && fly.HeadsetOn && fly.Facts != null && (fly.BatteryText == "") != h.Model.Family.Wireless, "pop-up at the tray");
                using var menu = new System.Windows.Forms.ContextMenuStrip();
                w.FillTrayMenu(menu.Items);
                Check.Equal("Open BaseDeck,Exit", string.Join(",", menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Select(i => i.Text)), "tray menu");
                Check.True(h.Written.All(x => h.Model.Family.Queries.Any(q => q.Opcode == x[1])), "only questions");
            }, h);
        }
    }

    [Test] static Task ThePopUpShowsFactsInsteadOfControls() => Ui.Run(async () =>
    {
        var f = new TrayFlyout();
        Ui.ShowOffScreen(f);
        f.Update(new FlyoutState { Title = "Arctis Nova 7X", Status = "Connected", Station = true, HeadsetOn = true, Battery = 75, BatteryText = "about 75%", Facts = [("Game/chat dial", "In the middle")] });
        await Ui.Idle();
        var text = string.Join("\n", Texts(f));
        Check.True(text.Contains("Arctis Nova 7X") && text.Contains("about 75%") && text.Contains("In the middle") && !text.Contains("Sidetone") && !f.VolSlider.IsVisible, text);
        f.Update(new FlyoutState { Station = true, HeadsetOn = true, Battery = 50 });
        await Ui.Idle();
        text = string.Join("\n", Texts(f));
        Check.True(text.Contains("Arctis Nova Pro Wireless") && text.Contains("50%") && text.Contains("Sidetone") && !text.Contains("In the middle"), text);
        f.ForceClose();
    });

    [Test] static Task TheFirstLaunchFitsAHeadsetThatIsOnlyShown() => WindowTests.Run(null, r => { r.Station = null; r.Bus = new SimulatedBus(SimulatedHeadset.Demo("nova7gen2")); }, async r =>
    {
        await Check.Eventually(() => r.Window.Welcome?.StateTitle.Text.EndsWith(": connected") == true, "which headset it is");
        Check.True(!r.Window.Welcome!.SoundCard.IsVisible && !r.Window.Welcome.KeysPart.IsVisible && !r.Window.PageModel.IsVisible, "nothing that can't be done with it");
        r.Window.EndWelcome();
        Check.True(r.Window.PageModel.IsVisible && !r.Window.PageHeadset.IsVisible, "its own page");
    });

    [Test] static Task TheMixWorksWithIt() => Window(r => r.Mix = BaseDeck.Audio.SimulatedMix.WithPrograms, async (r, _) =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabMix);
        await Check.Eventually(() => PageText(r.Window, r.Window.PageMix).Contains("Discord"), "the programs");
        Check.Equal((ushort)0x2232, r.Audio.Asked!.Value, "looks for this headset's sound output");
        Check.True(PageText(r.Window, r.Window.PageMix).Contains("only reads this headset"), "the dial is left alone");
    }, SimulatedHeadset.Demo("nova5"));

    [Test] static Task VolumeKeysAreLeftToWindows() => Window(_ => { }, async (r, _) =>
    {
        await r.Connected();
        Check.True(!r.Input.Active(), "the keys aren't taken");
        Check.True(!r.Window.VolSlider.IsEnabled, "no volume of its own");
        r.Window.VolSlider.Value = 80;
        await Task.Delay(300);
        Check.True(r.Bus!.Headsets[0].Written.All(w => w[1] is 0xB0 or 0x20 or 0x80 or 0x10), "nothing written");
    }, SimulatedHeadset.Demo("elite"));

    [Test] static Task TheWirelessBaseWins() => Window(r => r.Station = null, async (r, bus) =>
    {
        await r.Connected();
        Check.True(r.Window.PageModel.IsVisible, "the Nova 7 alone");
        r.Station = new SimulatedStation();
        bus.OtherPaths.Add(@"\\?\hid#vid_1038&pid_12e0&mi_04&col01#7&1&0&0000#");
        await Check.Eventually(() => r.Window.PageHeadset.IsVisible && r.Window.ConnText.Text == "Connected", "the base takes over", 8000);
        await Check.Eventually(() => r.Window.Notices.IsShown("others"), "and says so");
        Check.True(r.Window.BridgeCard.Visibility == Visibility.Visible && r.Window.VolSlider.IsEnabled, "with all its controls");
        int asked = bus.Headsets[0].Written.Count;
        WindowTests.Press(r.Window, "Got it");
        await Task.Delay(700);
        Check.True(!r.Window.Notices.IsShown("others") && AppSettings.Load().ModelNoticeSeen.Contains("also 2206"), "remembered");
        Check.Equal(asked, bus.Headsets[0].Written.Count, "the other one is left in peace");
    }, SimulatedHeadset.Demo("nova7"));

    [Test] static Task ABetterOneOfSeveralIsShownAndTheOthersAreNamed() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        Check.True(PageText(r.Window).Contains("Arctis Nova 5X") && PageText(r.Window).Contains("Also plugged in: Arctis Nova 3 (wired)"), "says which");
        bus.Swap([.. bus.Headsets, SimulatedHeadset.Demo("elite")]);
        await Check.Eventually(() => PageText(r.Window).Contains("Arctis Nova Elite") && r.Window.ConnText.Text == "Connected", "the preferred one plugged in later", 15000);
        Check.True(PageText(r.Window).Contains("Arctis Nova 5X, Arctis Nova 3 (wired)"), "names the others");
    }, SimulatedHeadset.Demo("nova3"), SimulatedHeadset.Demo("nova5x"));

    [Test] static Task AFirmwareUpdateThatChangesTheIdIsFollowed() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        Check.True(PageText(r.Window).Contains("about 75%"), "quarters");
        var old = bus.Headsets[0];
        bus.Swap();
        bus.Add(0x2207);
        old.Unplug();
        await Check.Eventually(() => r.Window.ConnText.Text == "Headset is being updated", "says that it is being updated");
        Check.True(r.Window.PageModel.IsVisible && bus.Touched.All(p => !p.Contains("2207")), "and leaves it alone");
        bus.OtherPaths.Clear();
        bus.Swap(H(0x22A5, "B0 03 4C 03 64 64 00 00 00 00"));
        await Check.Eventually(() => PageText(r.Window).Contains("Battery 76%"), "in percent from now on", 15000);
        Check.Equal("22A5", AppSettings.Load().LastModel);
        Check.True(!r.Window.Notices.IsShown("connection"), "advice gone");
    }, SimulatedHeadset.Demo("nova7"));

    [Test] static Task UnpluggedItsPageStaysAndItComesBack() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        var h = bus.Headsets[0];
        bus.Swap();
        h.Unplug();
        await Check.Eventually(() => r.Window.ConnText.Text == "Not plugged in", "noticed");
        await Task.Delay(700);
        Check.True(r.Window.PageModel.IsVisible && PageText(r.Window).Contains("Arctis Nova 5") && !PageText(r.Window).Contains("47%"), "its page, without old values");
        Check.Equal("Arctis Nova 5\nNot plugged in", r.Window.TrayText());
        bus.Swap(h);
        await r.Connected();
        Check.True(PageText(r.Window).Contains("Battery 47%"), "back");
    }, SimulatedHeadset.Demo("nova5"));

    [Test] static Task TheWiredNova3IsMissedWhenItIsGone() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        bus.Swap();
        await Check.Eventually(() => r.Window.ConnText.Text == "Not plugged in", "noticed");
        Check.True(bus.Touched.IsEmpty, "without ever opening it");
    }, SimulatedHeadset.Demo("nova3"));

    [Test] static Task AtStartTheLastHeadsetsPageIsShown() => WindowTests.Run("""{"LastModel":"2232"}""", r => { r.Station = null; r.Bus = new SimulatedBus(); }, async r =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("connection"), "told what to plug in");
        Check.True(r.Window.PageModel.IsVisible && PageText(r.Window).Contains("Arctis Nova 5"), "not a page about another headset");
        r.Station = new SimulatedStation();
        await r.Connected();
        Check.True(r.Window.PageHeadset.IsVisible && AppSettings.Load().LastModel == null, "until a wireless base is there");
    });

    [Test] static Task SleepLetsGoOfIt() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        var h = bus.Headsets[0];
        r.Window.Pause("The PC is going to sleep", MainWindow.PauseReason.Sleep);
        int before = h.Written.Count;
        h.Push(0xB9, 3);
        await Task.Delay(1000);
        Check.Equal(before, h.Written.Count, "silent while asleep");
        Check.Equal("The PC is going to sleep", r.Window.ConnText.Text);
        h.Answer("B0 03 03 1E 03 00");
        await r.Window.ResumeAsync(10, MainWindow.PauseReason.Sleep);
        await r.Connected();
        Check.True(PageText(r.Window).Contains("Battery 30%"), "read anew after waking up");
    }, SimulatedHeadset.Demo("nova5"));

    [Test] static async Task WrongPortsAndCablesAreExplained()
    {
        foreach (var (id, status, advice, model) in new (ushort, string, string, string?)[]
        {
            (0x2246, "Wrong USB port", "PC port 1", "Arctis Nova Elite"), (0x2247, "Wrong USB port", "PC port 1", "Arctis Nova Elite"), (0x2272, "Wrong USB port", "PC port 1", "Arctis Nova Elite"),
            (0x2292, "Base station is switched away", "USB-1", "Arctis Nova Pro Omni"), (0x2293, "Base station is switched away", "USB-1", "Arctis Nova Pro Omni"),
            (0x2204, "Only the charging cable", "dongle", null), (0x2203, "Headset is being updated", "update", null),
        })
            await Window(r => r.Bus!.Add(id), async (r, bus) =>
            {
                await Check.Eventually(() => r.Window.ConnText.Text == status, $"{id:X4}: {r.Window.ConnText.Text}");
                Check.True(Texts(r.Window.Notices).Any(t => t.Contains(advice)), "what to do");
                Check.Equal(model != null, r.Window.PageModel.IsVisible, "page");
                if (model != null) Check.True(PageText(r.Window).Contains(model), model);
                await Task.Delay(700);
                Check.True(bus.Touched.IsEmpty, $"{id:X4} was opened");
            });
    }

    [Test] static Task AHeadsetThatDoesNotAnswerIsAskedOnlyAFewTimes() => Window(_ => { }, async (r, bus) =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("connection"), "explained", 9000);
        Check.Equal("Not answering", r.Window.ConnText.Text);
        int asked = bus.Headsets[0].Written.Count;
        Check.True(asked <= 6, $"asked {asked} times");
        await Task.Delay(1500);
        Check.Equal(asked, bus.Headsets[0].Written.Count, "and then left in peace");
        bus.Headsets[0].Answer("B0 03 03 2F 03 00");
        r.Window.PageModel.AgainBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await r.Connected();
        Check.True(!r.Window.Notices.IsShown("connection"), "cleared");
    }, H(0x2232));

    [Test] static Task OneThatIsInUseIsExplainedAndTriedAgain() => Window(_ => { }, async (r, bus) =>
    {
        await Check.Eventually(() => r.Window.Notices.IsShown("connection") && Texts(r.Window.Notices).Any(t => t.Contains("Another app")), "explained");
        bus.Headsets[0].InUse = false;
        await r.Connected();
    }, InUse());
    private static SimulatedHeadset InUse() { var h = SimulatedHeadset.Demo("nova7"); h.InUse = true; return h; }

    [Test] static Task WithGgRunningItIsOnlyMentioned() => Window(r => r.Gg = true, async (r, _) =>
    {
        await r.Connected();
        await r.Window.PollBatteryAsync();
        await Ui.Idle();
        Check.True(PageText(r.Window).Contains("SteelSeries GG is running too") && !r.Window.Notices.IsShown("gg"), "no warning, nothing is fought over");
    }, SimulatedHeadset.Demo("nova7"));

    [Test] static Task TheReportIsCopiedWithAButton() => Window(_ => { }, async (r, _) =>
    {
        await r.Connected();
        r.Window.PageModel.ReportBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => r.Copied != null, "copied");
        Check.True(r.Copied!.StartsWith("BaseDeck test report") && r.Copied.Contains("Arctis Nova 7X") && !r.Copied.Contains("hid#"), "the report");
        Check.True(PageText(r.Window).Contains("Copied."), "said so");
        Check.True(r.Window.PageModel.AgainBtn.Visibility != Visibility.Visible, "no need to read this one again by hand");
    }, SimulatedHeadset.Demo("nova7"));

    [Test] static void LowBatteryIsSaidAsExactlyAsItIsKnown()
    {
        var a = new BatteryAlert();
        Check.Equal("About 25% left. Plug in the headset's USB-C cable.", a.Check(25, null, true, false, "about 25%", swappable: false));
        Check.Equal(null, a.Check(25, null, true, false, "about 25%", swappable: false));
        Check.Equal("Battery is nearly empty. Plug in the headset's USB-C cable.", a.Check(0, null, true, false, "nearly empty", swappable: false));
        Check.Equal("12% left. Your spare battery in the base station is at 100% if you want to swap it.", new BatteryAlert().Check(12, 100, true, false));
    }

    [Test] static void TheTrayIconShowsTheBattery()
    {
        using var plain = TrayIcon.Create();
        foreach (int level in new[] { 0, 25, 50, 100 })
        {
            using var icon = TrayIcon.Create(level);
            Check.True(icon.Size == plain.Size, "same size");
            using var bmp = icon.ToBitmap();
            int y = bmp.Height - 2, lit = Enumerable.Range(0, bmp.Width).Count(x => bmp.GetPixel(x, y) is { A: > 200 } c && c.R + c.G + c.B > 200);
            Check.Near(level / 100.0 * (bmp.Width - 2), lit, 1.5);
        }
    }

    [Test] static async Task EveryDemoStartsAndNoneIsTheRealThing()
    {
        Check.True(AppServices.DemoNames.Contains("nova7") && AppServices.DemoNames.Distinct().Count() == AppServices.DemoNames.Count(), "names");
        foreach (var name in AppServices.DemoNames)
        {
            var s = AppServices.Simulated(name);
            Check.True(s.Headsets is SimulatedBus && s.OpenStation() == null && s.Audio is Audio.SimulatedAudio, name);
        }
        Check.True(AppServices.Simulated().Headsets == null, "the plain demo is as it was");
        await Task.CompletedTask;
    }

    // ---- Found in review -------------------------------------------------------------------------

    [Test] static Task WithoutTheBaseItsNoticesGoToo() => Window(r => { r.Station = new SimulatedStation(); r.Gg = true; }, async (r, bus) =>
    {
        await r.Connected();
        await Check.Eventually(() => r.Window.Notices.IsShown("others") && r.Window.Notices.IsShown("gg"), "both said");
        var s = r.Station!;
        r.Station = null;
        s.Unplug();
        await Check.Eventually(() => r.Window.PageModel.IsVisible && r.Window.ConnText.Text == "Connected", "the Nova 7 takes over", 8000);
        await r.Window.PollBatteryAsync();
        Check.True(!r.Window.Notices.IsShown("others"), "nobody is told to unplug a base station that is gone");
        Check.True(!r.Window.Notices.IsShown("gg"), "nor that both set the same headset");
    }, SimulatedHeadset.Demo("nova7"));

    [Test] static async Task TheDialOfABaseStationIsKnownWhileTheHeadsetIsOff()
    {
        var h = SimulatedHeadset.Demo("elite");
        h.Answer("b0 00 00 01 00 37 64 09 00 00 01 05 00 04 01 03");
        await With(h, async r =>
        {
            Check.True(r.Reading is { Link: HeadsetLink.Off, Mix: (100, 100) }, "read");
            await r.ReadAsync(false);
            Check.True(r.Reading.Mix == (100, 100), "and not gone again with the next question");
        });
    }

    [Test] static async Task ABaseWhoseHeadsetIsOffIsNotAskedForEveryEvent()
    {
        var h = SimulatedHeadset.Demo("elite");
        h.Answer("b0 00 00 01 00 37 64 09 00 00 01 05 00 04 01 03");
        await With(h, async r =>
        {
            int asked = h.Written.Count;
            h.Push(0xB7, 0, 80, 1);
            await Check.Eventually(() => r.Reading.Spare == 80, "the spare's new level");
            await Task.Delay(600);
            Check.Equal(asked, h.Written.Count, "it said all there is to know");
        });
    }

    [Test] static async Task ShortEventsDoNoHarm()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            bool gone = false;
            r.Disconnected += () => gone = true;
            h.PushShort(0xB7, 0x50); h.PushShort(0xEE); h.PushShort(0xB7, 0x51, 0, 0);
            await Check.Eventually(() => r.Reading.Battery == 0x51, "read");
            await Task.Delay(150);
            Check.True(!gone, "still connected");
        });
    }

    [Test] static Task WhatIsOnlyReadAtTheStartCanBeReadAgain() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        await Check.Eventually(() => PageText(r.Window).Contains("Mute light"), "settings");
        await Check.Eventually(() => r.Window.PageModel.AgainBtn.Visibility == Visibility.Visible, "the EQ is only asked for at the start");
        bus.Headsets[0].Answer([0xA6, 0, 1, .. "Mine"u8, .. new byte[57]]);
        r.Window.PageModel.AgainBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => PageText(r.Window).Contains("EQ on the headset: Mine"), "new name");
        await Check.Eventually(() => PageText(r.Window).Contains("Refreshed."), "says that it has been done");
    }, SimulatedHeadset.Demo("nova7gen2"));

    [Test] static Task AHeadsetWithoutABatteryHasNoBatteryMessage() => Window(_ => { }, async (r, _) =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabSettings);
        await Ui.Idle();
        Check.True(r.Window.PageSettings.IsVisible && !r.Window.BatteryAlertCheck.IsVisible, "no such setting");
    }, SimulatedHeadset.Demo("prowired"));

    [Test] static Task TheTraySaysTheSameAsTheWindow() => Window(r => r.Bus!.Add(0x2246), async (r, _) =>
    {
        await Check.Eventually(() => r.Window.ConnText.Text == "Wrong USB port", "known");
        Check.Equal("Arctis Nova Elite\nWrong USB port", r.Window.TrayText());
    });

    [Test] static async Task AnEqWithoutANameDoesNotKeepTheOldOne()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        await With(h, async r =>
        {
            Check.Equal("Flat", r.Reading.EqName);
            h.Answer([0xA6, 0, 1, .. new byte[61]]);
            await r.ReadAsync(true);
            Check.Equal(null, r.Reading.EqName);
        });
    }

    /// <summary>The form of some of these is only expected. Without a report from such a one, nobody would ever learn what it is.</summary>
    [Test] static Task OneOfAnotherFormIsNotAskedButCanBeReported() => Window(_ => { }, async (r, bus) =>
    {
        await Check.Eventually(() => r.Window.ConnText.Text == "Can't be read", "not read");
        Check.True(r.Window.Notices.TextOf("connection")!.Contains("copy a test report") && !r.Window.Notices.TextOf("connection")!.Contains("Unplug"), "unplugging wouldn't help");
        Check.True(r.Window.PageModel.ReportBtn.IsVisible && !r.Window.PageModel.AgainBtn.IsVisible, "a report can be made");
        r.Window.PageModel.ReportBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => r.Copied != null, "copied");
        Check.True(r.Copied!.Contains("Has: mi_04, page FFC0/01, lengths 33/33/0") && r.Copied.Contains("settings: not asked") && !r.Copied.Contains("hid#"), r.Copied);
        Check.True(bus.Headsets[0].Written.IsEmpty, "nothing was sent");
    }, new SimulatedHeadset(HeadsetModels.Find(0x12CB)! with { Family = HeadsetModels.Find(0x12CB)!.Family with { Length = 33 } }));

    [Test] static Task TheReportOfAWiredNova3TellsItsForm() => Window(_ => { }, async (r, bus) =>
    {
        await r.Connected();
        r.Window.PageModel.ReportBtn.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Check.Eventually(() => r.Copied != null, "copied");
        Check.True(r.Copied!.Contains("Has: mi_04, page FFC0/01, lengths 64/64/0") && bus.Headsets[0].Written.IsEmpty, r.Copied);
    }, SimulatedHeadset.Demo("nova3"));

    [Test] static Task OnePulledOutWhileItIsOpenedIsNotKept() => Window(r => r.Bus!.Headsets[0].PulledOutWhileOpening = true, async (r, bus) =>
    {
        await Check.Eventually(() => !bus.Touched.IsEmpty, "opened");
        await Task.Delay(700);
        bus.Headsets[0].PulledOutWhileOpening = false; // plugged in again before anyone looked
        await r.Connected();
        Check.True(PageText(r.Window).Contains("Battery 47%"), "read");
    }, SimulatedHeadset.Demo("nova5"));

    [Test] static Task WhatIsNotKnownAboutTheVolumeIsSaid() => Window(_ => { }, async (r, _) =>
    {
        await r.Connected();
        Check.True(PageText(r.Window).Contains("haven't confirmed yet whether Windows volume controls") && !PageText(r.Window).Contains("Controlled by Windows volume"), PageText(r.Window));
    }, SimulatedHeadset.Demo("omni"));

    [Test] static Task ANameThatIsNotUnderstoodStaysOutOfTheLog() => Ui.Run(async () =>
    {
        File.Delete(ErrorLog.FilePath);
        var h = SimulatedHeadset.Demo("nova7gen2");
        h.Answer([0xA6, 0, 7, .. "dog"u8, .. new byte[58]]);
        await With(h, r => { Check.True(r.Report("1", null, []).Contains("the name is left out"), "report"); return Task.CompletedTask; });
        string log = File.ReadAllText(ErrorLog.FilePath);
        File.Delete(ErrorLog.FilePath);
        Check.True(log.Contains("unexpected EQ name reply") && !log.Contains("64 6F 67"), log);
    });
}

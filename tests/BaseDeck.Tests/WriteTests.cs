using System.IO;
using System.Windows;
using System.Windows.Controls;
using BaseDeck.Device.Models;
using BaseDeck.Eq;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>Experimental writes to the headsets nobody has tried them on: only when allowed, only after a backup, and over at the first odd answer.</summary>
internal static class WriteTests
{
    private static IEnumerable<HeadsetFamily> Families => HeadsetModels.All.Select(m => m.Family).Distinct();
    private static string BackupFile(SimulatedHeadset h) => Path.Combine(AppEnv.DataDir, $"headset-before-{h.Model.Id:X4}.json");
    private static double[] Curve => [4, 2, 0, -1, -2, 0, 1, 3, 5, -4];

    /// <summary>A headset that has been read, and is ready to be written to unless a reason is expected.</summary>
    private static async Task With(SimulatedHeadset h, Func<ReadOnlyHeadset, Task> test, bool allow = true)
    {
        File.Delete(BackupFile(h));
        using var r = new HeadsetFinder(new SimulatedBus(h)).Open(h.Model, toWrite: true)!;
        await r.StartAsync();
        if (allow) Check.Equal(null, await r.AllowWritesAsync(), h.Model.Name + ": why not");
        try { await test(r); }
        finally { File.Delete(BackupFile(h)); ForgetLog(); }
    }

    /// <summary>What went wrong here was meant to. Several of these run at once, and one of them may be writing to it just now.</summary>
    private static void ForgetLog() { try { File.Delete(ErrorLog.FilePath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    private static string Sent(SimulatedHeadset h) => string.Join(" ", h.Commands.Select(c => Convert.ToHexString(c).TrimEnd('0')));
    private static WriteControl Control(ReadOnlyHeadset r, string label) => r.Model.Controls.Single(c => c.Label == label);

    // ---- What there is to change ----------------------------------------------------------------

    [Test] static void EveryOneOfTheNineFamiliesCanBeTried()
    {
        Check.Equal(9, Families.Count(), "families");
        foreach (var f in Families)
        {
            var controls = f.Controls.ToList();
            Check.True(controls.Count >= 3, $"{f.Name}: {controls.Count} settings");
            Check.Equal(controls.Count, controls.Select(c => c.Opcode).Distinct().Count(), f.Name + ": each once");
            foreach (var c in controls)
            {
                Check.True(c.Values.Length > 1 && c.Values.All(v => c.Text(v).Length > 0 && f.IsWrite(c.Encode(v))), $"{f.Name}: every value of {c.Label} has a name and is a known command");
                foreach (int v in new[] { -1, 256, c.Values.Max() + 1 }) Check.Throws<ArgumentOutOfRangeException>(() => c.Encode(v), $"{f.Name}: {c.Label} {v}");
            }
            Check.True(!controls.Any(c => c.Opcode == 0x25), f.Name + ": never the volume, where 0 is the loudest");
        }
        Check.True(HeadsetModels.Find(0x220A)!.Controls.All(c => c.Label != "Sidetone"), "nothing that does nothing on this one");
        Check.Equal("380103", Convert.ToHexString(HeadsetModels.Find(0x2270)!.Controls.Single(c => c.Label == "Sidetone").Encode(3)), "switch and level go out together");
        Check.Equal("380001", Convert.ToHexString(HeadsetModels.Find(0x2270)!.Controls.Single(c => c.Label == "Sidetone").Encode(0)), "off");
    }

    [Test] static void OnlyWellFormedCurvesPassForOne()
    {
        foreach (var f in Families.Where(f => f.CanWriteEq))
        {
            var messages = f.EqMessages("Mine", HardwareEq.AsBands(Curve));
            foreach (var m in messages)
            {
                Check.True(f.IsEqWrite(m.Payload) || f.IsWrite(m.Payload), $"{f.Name}: {m.Payload[0]:X2} is recognised");
                Check.True(!f.IsEqWrite([.. m.Payload, 0]) && !f.IsWrite([.. m.Payload, 0]), "not with something behind it");
                Check.True(!f.IsEqWrite(m.Payload[..^1]) && !f.IsWrite(m.Payload[..^1]), "nor cut off");
            }
            var bands = messages.First(m => m.Payload[0] is 0x33 or 0x1B).Payload;
            var bad = (byte[])bands.Clone();
            bad[^1] = 0xFF;
            Check.True(!f.IsEqWrite(bad) && !f.IsWrite(bad), f.Name + ": nor with a value out of range");
            Check.Throws<ArgumentException>(() => f.EqMessages("Mine", HardwareEq.AsBands(Curve.Select(g => g * 5).ToArray())), f.Name + ": 25 dB");
            Check.Throws<ArgumentException>(() => f.EqMessages("Mine", HardwareEq.AsBands(Curve).Take(5).ToArray()), f.Name + ": five bands");
        }
        Check.True(!HeadsetModels.Find(0x12EC)!.Family.CanWriteEq && !HeadsetModels.Find(0x2258)!.Family.CanWriteEq, "none where it isn't known what the bands mean");
    }

    // ---- Permission -----------------------------------------------------------------------------

    [Test] static async Task NothingGoesOutUntilItIsAllowedAndAfterItIsForbidden()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            var c = Control(r, "Sidetone");
            Check.True(!r.WritesOn && r.Backup == null && !File.Exists(BackupFile(h)), "read-only, without a file");
            Check.Equal(WriteResult.NotSent, await r.ChangeAsync(c, 2));
            Check.Equal(WriteResult.NotSent, await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve)));
            Check.Equal(WriteResult.NotSent, await r.SaveAsync());
            await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync(c.Encode(2)), "refused at the last moment too");
            Check.Equal(null, await r.AllowWritesAsync());
            Check.Equal(WriteResult.Confirmed, await r.ChangeAsync(c, 2));
            r.ForbidWrites();
            Check.Equal(WriteResult.NotSent, await r.ChangeAsync(c, 5));
            await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync(c.Encode(5)), "refused again");
            Check.Equal("3902", Sent(h), "all that was ever sent");
        }, allow: false);
    }

    [Test] static async Task AllowedOnlyWhatIsListedGoesOut()
    {
        await Task.WhenAll(SimulatedHeadset.Demos.Select(async demo =>
        {
            var h = demo.Create();
            await With(h, async r =>
            {
                var f = h.Model.Family;
                h.Written.Clear();
                for (int op = 0; op < 256; op++)
                    foreach (byte[] payload in new byte[][] { [(byte)op], [(byte)op, 0xFF], [(byte)op, 0xFF, 0xFF, 0xFF, 0xFF], [(byte)op, 0, 0, 0, 0, 0, 0] })
                        if (!f.MayAsk(payload) && !f.IsWrite(payload) && !f.IsEqWrite(payload)) await Check.ThrowsAsync<InvalidOperationException>(() => r.SendAsync(payload), $"{demo.Name}: {Convert.ToHexString(payload)}");
                Check.True(h.Written.IsEmpty, demo.Name + ": nothing sent");
            });
        }));
    }

    [Test] static async Task SwitchingItOffInTheMiddleOfAChangeIsQuiet()
    {
        var h = SimulatedHeadset.Demo("nova3wireless"); // its EQ goes out in two parts, with a pause in between
        await With(h, async r =>
        {
            bool stopped = false;
            r.WritesStopped += _ => stopped = true;
            h.OnCommand = _ => r.ForbidWrites();
            Check.Equal(WriteResult.NotSent, await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve)));
            Check.True(h.Commands.Count == 1 && !stopped, "the second part stays here, and nobody is alarmed");
        });
    }

    /// <summary>Switches writing off at the moment the messages are looked through, just after it was seen to be on.</summary>
    private sealed class SwitchingOff(ReadOnlyHeadset r, params EqMessage[] messages) : IReadOnlyList<EqMessage>
    {
        public int Count => messages.Length;
        public EqMessage this[int i] => messages[i];
        public IEnumerator<EqMessage> GetEnumerator() { r.ForbidWrites(); return messages.AsEnumerable().GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Test] static async Task SwitchingItOffJustBeforeAChangeIsQuietToo()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            // From another thread this takes luck; here the list does it, in the only method that writes.
            var write = typeof(ReadOnlyHeadset).GetMethod("WriteAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var arguments = write.GetParameters().Select(p => (object?)(p.ParameterType == typeof(string) ? "39" : p.ParameterType == typeof(bool) ? true
                : p.ParameterType == typeof(IReadOnlyList<EqMessage>) ? new SwitchingOff(r, new EqMessage(Control(r, "Sidetone").Encode(2)))
                : p.ParameterType == typeof(Func<HeadsetReading, bool>) ? (Func<HeadsetReading, bool>)(_ => true) : (Func<HeadsetReading, string?>)(_ => null))).ToArray();
            Check.Equal(WriteResult.NotSent, await (Task<WriteResult>)write.Invoke(r, arguments)!);
            Check.True(h.Commands.IsEmpty, "nothing sent, and no error");
        });
    }

    [Test] static async Task OneThatAnswersOddlyOrNotAtAllIsNotWrittenTo()
    {
        var odd = new SimulatedHeadset(HeadsetModels.Find(0x2206)!, "B0 03 05 03 64 64");
        await With(odd, async r =>
        {
            Check.True((await r.AllowWritesAsync())!.Contains("battery 5 of 4") && !r.WritesOn, "odd");
            Check.True(!File.Exists(BackupFile(odd)), "and nothing it said is kept as its settings");
        }, allow: false);
        await With(new SimulatedHeadset(HeadsetModels.Find(0x2206)!), async r => Check.True((await r.AllowWritesAsync())!.Contains("isn't answering") && !r.WritesOn, "silent"), allow: false);
        var known = HeadsetModels.Find(0x2202)!;
        var boot = new SimulatedHeadset(new HeadsetModel(0x2203, "Bootloader", known.Family), "B0 03 03 03 64 64");
        using var forced = new ReadOnlyHeadset(boot.Model, boot.Open(boot.Info(boot.Paths[0])!), null);
        Check.True(await forced.AllowWritesAsync() != null && !forced.WritesOn && boot.Written.IsEmpty, "one that is being updated, whatever is asked for");
    }

    /// <summary>Each question after the first, on headsets that have several: left out (no answer), or answered with nonsense.</summary>
    private static readonly (string Demo, string Question, string? Nonsense)[] Spoilt =
    [
        ("nova5", "20", "20 01"), ("nova5", "A0", "A0 07 04"), ("nova5", "20", null), ("nova5", "A0", null),
        ("nova7gen2", "20", "20 09 09 09"), ("nova7gen2", "A0", null), ("nova7gen2", "3200", "32 00 EE EE EE"), ("nova7gen2", "A600", "A6 00 07 46"),
        ("nova3wireless", "20", null), ("nova3wireless", "52", "52 00 33"), ("elite", "20", "20 01"), ("elite", "80", "80 77 01"), ("omni", "20", null), ("prowired", "80", null),
    ];

    private static void Spoil(SimulatedHeadset h, string question, string? nonsense)
    {
        if (nonsense == null) h.Replies.TryRemove(question, out _);
        else
        {
            // As long as a real one: a report has a fixed length, and one that doesn't fit in would never arrive.
            var reply = new byte[h.Model.Family.Queries.First(q => Convert.ToHexString(q.Payload) == question).Feature ? 200 : h.Model.Family.Length - 1];
            Convert.FromHexString(nonsense.Replace(" ", "")).CopyTo(reply, 0);
            h.Replies[question] = reply;
        }
    }

    [Test] static async Task EveryQuestionMustBeAnsweredBeforeAnythingIsWritten()
    {
        await Task.WhenAll(Spoilt.Select(async x =>
        {
            var h = SimulatedHeadset.Demo(x.Demo);
            // Another id for each, since several share a model and with it the backup's file.
            h = Renamed(h, (ushort)(0xE000 + Array.IndexOf(Spoilt, x)));
            Spoil(h, x.Question, x.Nonsense);
            await With(h, async r =>
            {
                string what = $"{x.Demo}, {x.Question} {x.Nonsense ?? "unanswered"}";
                var why = await r.AllowWritesAsync();
                Check.True(why != null && !r.WritesOn, what + ": not allowed");
                Check.True(why!.Contains(x.Nonsense == null ? "answer" : "made no sense"), what + ": " + why);
                Check.Equal(WriteResult.NotSent, await r.ChangeAsync(h.Model.Controls[0], h.Model.Controls[0].Values[0]), what);
                Check.True(h.Commands.IsEmpty && !File.Exists(BackupFile(h)), what + ": nothing sent, and half of the settings aren't kept as all of them");
            }, allow: false);
        }));
    }

    /// <summary>The same headset under another product id.</summary>
    private static SimulatedHeadset Renamed(SimulatedHeadset h, ushort id)
    {
        var other = new SimulatedHeadset(h.Model with { Id = id });
        foreach (var (q, reply) in h.Replies) other.Replies[q] = reply;
        return other;
    }

    /// <summary>Allowed while the headset was off, when most of it can't be asked.</summary>
    [Test] static async Task WhatCouldNotBeAskedIsAskedBeforeTheFirstChange()
    {
        const string Off = "B0 02 35 00 64 64 00 00 01 00", On = "B0 03 64 03 63 64 00 00 01 00";
        async Task Try(ushort id, Action<SimulatedHeadset> spoil, WriteResult expected)
        {
            var h = Renamed(SimulatedHeadset.Demo("nova7gen2"), id);
            h.Answer(Off);
            await With(h, async r =>
            {
                string? stopped = null;
                r.WritesStopped += why => stopped = why;
                Check.True(r.WritesOn && r.Backup!.Empty, "allowed, with nothing to back up yet");
                spoil(h);
                h.Answer(On);
                h.PushReply(Convert.FromHexString(On.Replace(" ", ""))); // GG asked, so its answer tells first that the headset is on
                await Check.Eventually(() => r.Reading.Link == HeadsetLink.On, "on");
                Check.Equal(expected, await r.ChangeAsync(Control(r, "Sidetone"), 3), $"{id:X4}");
                Check.Equal(expected == WriteResult.Confirmed, stopped == null && r.WritesOn, "still allowed");
                if (expected == WriteResult.Confirmed) Check.True(r.Backup!.Values["39"] == 1 && r.Backup.Eq != null, "the old values were read and kept first");
                else Check.True(h.Commands.IsEmpty, "nothing was sent");
            });
        }
        await Task.WhenAll(
            Try(0xE101, _ => { }, WriteResult.Confirmed),
            Try(0xE102, h => Spoil(h, "20", null), WriteResult.Stopped),
            Try(0xE103, h => Spoil(h, "20", "20 09 09 09"), WriteResult.Stopped),
            Try(0xE104, h => Spoil(h, "3200", null), WriteResult.Stopped));
    }

    [Test] static async Task AQuestionThatFailsLaterEndsItBeforeTheNextChange()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            string? stopped = null;
            r.WritesStopped += why => stopped = why;
            Spoil(h, "A0", null);
            await r.ReadAsync(all: true);
            Check.Equal(WriteResult.Stopped, await r.ChangeAsync(Control(r, "Sidetone"), 5));
            Check.True(stopped?.Contains("power settings") == true && !r.WritesOn && h.Commands.IsEmpty, "says which: " + stopped);
        });
    }

    /// <summary>The rest of the answer makes sense, but this one value doesn't: there is nothing to put back, and nothing to check against.</summary>
    [Test] static async Task ASettingWhoseValueIsNotUnderstoodIsLeftAlone()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        h.Answer("B0 03 64 03 63 64 00 00 77 00");
        await With(h, async r =>
        {
            Check.Equal(WriteResult.NotUnderstood, await r.ChangeAsync(Control(r, "In a Bluetooth call"), 2));
            Check.True(h.Commands.IsEmpty && r.WritesOn, "nothing sent; the others can still be changed");
            Check.Equal(WriteResult.Confirmed, await r.ChangeAsync(Control(r, "Sidetone"), 2));
        });
    }

    // ---- Changing -------------------------------------------------------------------------------

    [Test] static async Task EverySettingOfEveryFamilyIsWrittenAndCheckedAgainstTheAnswer()
    {
        await Task.WhenAll(SimulatedHeadset.Demos.Select(async demo =>
        {
            var h = demo.Create();
            await With(h, async r =>
            {
                foreach (var c in h.Model.Controls)
                    foreach (int v in new[] { c.Values[^1], c.Values[0] })
                    {
                        bool told = r.Reading.Values.ContainsKey(c.Opcode);
                        h.Commands.Clear();
                        var result = await r.ChangeAsync(c, v);
                        Check.Equal(told ? WriteResult.Confirmed : WriteResult.Sent, result, $"{demo.Name}: {c.Label} {v}");
                        var expected = c.Encode(v);
                        Check.True(h.Commands.Single().AsSpan().StartsWith(expected) && !h.Commands.Single().AsSpan(expected.Length).ContainsAnyExcept((byte)0), $"{demo.Name}: {c.Label} as documented, once");
                        if (told) Check.Equal(v, r.Reading.Values[c.Opcode], $"{demo.Name}: {c.Label} is shown");
                    }
                Check.True(r.WritesOn, demo.Name + ": still on");
            });
        }));
    }

    [Test] static async Task ACurveIsWrittenAndComesBack()
    {
        await Task.WhenAll(SimulatedHeadset.Demos.Where(d => d.Create().Model.Family.CanWriteEq).Select(async demo =>
        {
            var h = demo.Create();
            await With(h, async r =>
            {
                bool told = r.Reading.OwnEq != null;
                Check.Equal(told ? WriteResult.Confirmed : WriteResult.Sent, await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve)), demo.Name);
                if (told) for (int i = 0; i < 10; i++) Check.Near(Curve[i], r.Reading.OwnEq![i].Gain, 0.01, $"{demo.Name}: band {i}");
                if (h.Model.Family.CanSave)
                {
                    h.Commands.Clear();
                    Check.Equal(WriteResult.Sent, await r.SaveAsync(), demo.Name + ": save");
                    Check.Equal("09", Sent(h));
                }
            });
        }));
        var wired = SimulatedHeadset.Demo("prowired");
        await With(wired, async r =>
        {
            await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve));
            Check.True(Sent(wired).StartsWith("2E04 33"), "first the slot that plays it: " + Sent(wired));
            Check.Equal("Custom", r.Reading.EqName);
        });
    }

    // ---- Backup ---------------------------------------------------------------------------------

    [Test] static async Task TheOldSettingsAreInAFileBeforeAnythingIsSent()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        await With(h, async r =>
        {
            string first = File.ReadAllText(BackupFile(h));
            Check.True(first.Contains("\"39\": 1") && first.Contains("\"EqName\": \"Flat\"") && h.Commands.IsEmpty, first);
            bool noted = false;
            h.OnCommand = d => noted = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BackupFile(h))).RootElement.GetProperty("Written").EnumerateArray().Any(e => e.GetString() == "39");
            await r.ChangeAsync(Control(r, "Sidetone"), 1);
            Check.True(noted, "the file says what is about to change");
            h.OnCommand = null;
            await r.ChangeAsync(Control(r, "Sidetone"), 3);
            await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve));
            Check.Equal(3, r.Reading.Values[0x39]);
            Check.True(r.Backup!.Values["39"] == 1 && r.Backup.Eq!.All(b => b.Gain == 0), "still the old values");

            Check.Equal(WriteResult.Confirmed, await r.RestoreAsync(), "put back");
            Check.True(r.Reading.Values[0x39] == 1 && r.Reading.Eq!.All(b => b.Gain == 0) && r.Reading.EqName == "Flat", "as it was");
            h.Commands.Clear();
            Check.Equal(WriteResult.Confirmed, await r.RestoreAsync(), "once more");
            Check.True(h.Commands.IsEmpty, "sends nothing that is so already");
        });
    }

    /// <summary>A headset can have bands that are switched off. They are stored with a frequency no band can have.</summary>
    private static byte[] WithUnusedBands(string question, int at, SimulatedHeadset h)
    {
        var reply = (byte[])h.Replies[question].Clone();
        foreach (int band in new[] { 0, 9 }) (reply[at + band * 6], reply[at + band * 6 + 1]) = (0x21, 0x4E); // 20001
        return reply;
    }

    [Test] static async Task ACurveWithUnusedBandsIsPutBack()
    {
        foreach (var (demo, question, at) in new[] { ("nova7gen2", "3200", 2), ("nova5", "20", 1), ("nova3wireless", "20", 1), ("elite", "20", 1) })
        {
            var h = SimulatedHeadset.Demo(demo);
            h.Replies[question] = WithUnusedBands(question, at, h);
            var before = h.Replies[question].AsSpan(at, 60).ToArray();
            await With(h, async r =>
            {
                Check.True(r.Reading.OwnEq is { } eq && !eq[0].Enabled && eq[1].Enabled && !eq[9].Enabled, demo + ": read as unused");
                Check.Equal(WriteResult.Confirmed, await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve)), demo);
                Check.True(r.Reading.OwnEq!.All(b => b.Enabled), demo + ": all in use now");
                Check.Equal(WriteResult.Confirmed, await r.RestoreAsync(), demo + ": put back");
                Check.True(h.Replies[question].AsSpan(at, 60).SequenceEqual(before), $"{demo}: every byte as it was");
            });
        }
        var format = new EqFormat(true, 1, 5);
        var odd = new ParametricBand(FilterType.Notch, 0, 99, 0, Enabled: false);
        Check.True(format.Decode(format.Encode(Enumerable.Repeat(odd, 10).ToArray()))!.All(b => !b.Enabled), "what an unused band would do doesn't matter");
        Check.Throws<ArgumentOutOfRangeException>(() => format.Encode(odd with { Enabled = true }), "for one in use it does");
    }

    [Test] static async Task ALaterStartKeepsTheFirstBackup()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            await r.ChangeAsync(Control(r, "Sidetone"), 9);
            using var again = new HeadsetFinder(new SimulatedBus(h)).Open(h.Model)!;
            await again.StartAsync();
            Check.Equal(null, await again.AllowWritesAsync());
            Check.True(again.Reading.Values[0x39] == 9 && again.Backup!.Values["39"] == 3, "not the changed value");
        });
    }

    [Test] static async Task ThePresetOfABaseStationIsPutBackToo()
    {
        var h = SimulatedHeadset.Demo("prowired");
        await With(h, async r =>
        {
            Check.Equal("Flat", r.Reading.EqName);
            await r.WriteEqAsync("Mine", HardwareEq.AsBands(Curve));
            Check.Equal(WriteResult.Confirmed, await r.RestoreAsync());
            Check.True(r.Reading.EqName == "Flat" && r.Reading.CustomSlot!.All(b => b.Gain == 0), "its own preset, and the old curve in the Custom slot");
        });
    }

    [Test] static async Task WithoutABackupNothingIsSent()
    {
        var h = SimulatedHeadset.Demo("nova5");
        await With(h, async r =>
        {
            Directory.CreateDirectory(BackupFile(h)); // can neither be read nor written
            try
            {
                Check.True((await r.AllowWritesAsync())!.Contains("couldn't be backed up") && !r.WritesOn, "not allowed");
                Directory.Delete(BackupFile(h));
                Check.Equal(null, await r.AllowWritesAsync());
                File.Delete(BackupFile(h));
                Directory.CreateDirectory(BackupFile(h));
                Check.Equal(WriteResult.NoBackup, await r.ChangeAsync(Control(r, "Sidetone"), 5));
                Check.True(h.Commands.IsEmpty, "nothing sent");
            }
            finally { if (Directory.Exists(BackupFile(h))) Directory.Delete(BackupFile(h)); }
        }, allow: false);
    }

    // ---- Back to read-only ----------------------------------------------------------------------

    [Test] static async Task AnythingUnexpectedEndsIt()
    {
        async Task Ends(string what, string reason, Action<SimulatedHeadset> spoil, string name = "nova7gen2")
        {
            var h = SimulatedHeadset.Demo(name);
            await With(h, async r =>
            {
                var why = new List<string>();
                r.WritesStopped += w => { lock (why) why.Add(w); };
                spoil(h);
                var c = Control(r, "Sidetone");
                Check.Equal(WriteResult.Stopped, await r.ChangeAsync(c, 3), what);
                Check.True(!r.WritesOn && why.Count == 1 && why[0].Contains(reason), $"{what}: {string.Join(" / ", why)}");
                int sent = h.Commands.Count;
                Check.Equal(WriteResult.NotSent, await r.ChangeAsync(c, 2), what + ": afterwards");
                Check.Equal(sent, h.Commands.Count, what + ": nothing more is sent");
                Check.True(File.Exists(BackupFile(h)), "the backup stays");
            });
        }
        await Task.WhenAll(
            Ends("a value it doesn't take", "still Low instead of High", h => h.IgnoresCommands = true),
            Ends("an error from Windows", "refused a command", h => h.RefusesCommands = true, "nova3wireless"),
            Ends("silence", "stopped answering", h => h.OnCommand = _ => h.Replies.Clear(), "nova5"),
            Ends("nonsense", "made no sense", h => h.OnCommand = _ => h.Corrupt = d => { d.AsSpan(1).Fill(0xEE); return d; }, "elite"),
            Ends("a first generation one that sends nonsense", "made no sense", h => h.OnCommand = _ => h.Corrupt = d => { d[1] = 9; return d; }, "nova7"));
    }

    [Test] static async Task NonsenseBetweenChangesEndsItToo()
    {
        var h = SimulatedHeadset.Demo("nova7");
        await With(h, async r =>
        {
            string? why = null;
            r.WritesStopped += w => why = w;
            int n = 0;
            h.Corrupt = d => { if (n++ == 0) d[2] = 0xEE; return d; };
            await r.ReadAsync(all: false);
            Check.True(r.WritesOn && why == null, "one garbled answer is asked for again, as always");
            h.Corrupt = d => { d[2] = 0xEE; return d; };
            await r.ReadAsync(all: false);
            Check.True(!r.WritesOn && why?.Contains("made no sense") == true, "two are another headset than the one the commands are for");
        });
    }

    [Test] static async Task BeingOffOrUnpluggedIsNotHeldAgainstIt()
    {
        var off = SimulatedHeadset.Demo("nova5");
        await With(off, async r =>
        {
            off.Push(0xB9, 2);
            await Check.Eventually(() => r.Reading.Link == HeadsetLink.Off, "off");
            Check.Equal(WriteResult.HeadsetOff, await r.ChangeAsync(Control(r, "Sidetone"), 5));
            Check.True(off.Commands.IsEmpty && r.WritesOn, "nothing sent, still allowed");
        });
        var gone = SimulatedHeadset.Demo("nova7gen2");
        await With(gone, async r =>
        {
            bool stopped = false, left = false;
            r.WritesStopped += _ => stopped = true;
            r.Disconnected += () => left = true;
            gone.OnCommand = _ => gone.Unplug();
            Check.Equal(WriteResult.NotSent, await r.ChangeAsync(Control(r, "Sidetone"), 3), "pulled out during a change");
            await Check.Eventually(() => left, "noticed");
            Check.True(!stopped, "that isn't the command's fault");
        });
        var switched = SimulatedHeadset.Demo("nova7gen2");
        await With(switched, async r =>
        {
            switched.OnCommand = _ => switched.Answer("B0 02 35 00 64 64 00 00 01 00");
            Check.Equal(WriteResult.Sent, await r.ChangeAsync(Control(r, "In a Bluetooth call"), 2), "switched off during a change");
            Check.True(r.WritesOn, "nobody can say whether it worked");
        });
    }

    // ---- In the window --------------------------------------------------------------------------

    private static Task Window(string settings, SimulatedHeadset h, Func<WindowTests.Rig, Task> test) => WindowTests.Run(settings, r => { r.Station = null; r.Bus = new SimulatedBus(h); }, async r =>
    {
        await r.Connected();
        await Ui.Idle(100);
        try { await test(r); }
        finally { r.Window.ForceClose(); ForgetLog(); }
    });

    private static List<string> Chosen => AppSettings.Load().ExperimentalWrites;

    [Test] static Task TheSwitchIsOffAndSaysWhatItDoes()
    {
        var h = SimulatedHeadset.Demo("nova5");
        return Window("{}", h, async r =>
        {
            var w = r.Window;
            w.ShowPage(w.TabSettings);
            await Ui.Idle();
            Check.True(w.WritesCard.IsVisible && w.WritesCheck.IsChecked == false && w.WritesCheck.IsEnabled, "offered, not chosen");
            Check.Equal("Enable experimental writes for this model", ((TextBlock)w.WritesCheck.Content).Text);
            foreach (var part in new[] { "Arctis Nova 5", "nobody has confirmed them", "backs up its current settings first", "documented range", "goes back to read-only", "Firmware is never touched" }) Check.True(w.WritesText.Text.Contains(part), part);
            Check.True(w.PageModel.WriteCard.Visibility == Visibility.Collapsed && h.Commands.IsEmpty, "no controls");
        });
    }

    [Test] static Task SwitchedOnItCanBeChangedAndStaysOn()
    {
        var h = SimulatedHeadset.Demo("nova5");
        return Window("{}", h, async r =>
        {
            var w = r.Window;
            w.WritesCheck.IsChecked = true;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "controls");
            Check.True(w.WritesStatus.Text.Contains("backed up") && File.Exists(BackupFile(h)) && h.Commands.IsEmpty, "backed up, nothing sent: " + w.WritesStatus.Text);
            Check.True(w.PageModel.ModeTitle.Text.Contains("on") && Chosen.SequenceEqual(["2232"]), "said and remembered");
            var box = w.PageModel.WriteBox(0x39)!;
            Check.Equal(3, box.SelectedIndex, "shows what the headset has");
            box.SelectedIndex = 7;
            await Check.Eventually(() => w.PageModel.WriteStatus.Text == "Sidetone: 7 of 10. Confirmed by the headset.", w.PageModel.WriteStatus.Text);
            Check.Equal("3907", Sent(h));
            w.PageModel.EqBox!.SelectedIndex = 1;
            await Check.Eventually(() => w.PageModel.WriteStatus.Text.StartsWith("EQ: ") && w.PageModel.WriteStatus.Text.Contains("Confirmed"), "a preset as its EQ");
            Check.True(w.WritesRestoreBtn.Visibility == Visibility.Visible, "there is something to put back");
            await w.RestoreModelAsync();
            Check.True(w.PageModel.WriteBox(0x39)!.SelectedIndex == 3 && w.WritesStatus.Text == "Original settings restored.", w.WritesStatus.Text);

            // The next start.
            h.Commands.Clear();
            w.ForceClose();
            r.Window = w = r.NewWindow();
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "on again by itself", 8000);
            Check.True(h.Commands.IsEmpty && w.WritesCheck.IsChecked == true, "and nothing is sent for that");
            w.WritesCheck.IsChecked = false;
            await Ui.Idle();
            Check.True(w.PageModel.WriteCard.Visibility == Visibility.Collapsed && Chosen.Count == 0 && w.PageModel.ModeTitle.Text == "Read-only for now", "off at once");
        });
    }

    [Test] static Task AnOddAnswerSwitchesItOffForGood()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        return Window("""{"ExperimentalWrites":["22A1","2232"]}""", h, async r =>
        {
            var w = r.Window;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "on from the last time", 8000);
            h.IgnoresCommands = true;
            w.PageModel.WriteBox(0x39)!.SelectedIndex = 3;
            await Check.Eventually(() => w.Notices.IsShown("writes"), "told", 8000);
            Check.True(w.Notices.TextOf("writes")!.Contains("read-only because") && w.Notices.TextOf("writes")!.Contains("still Low instead of High"), w.Notices.TextOf("writes")!);
            Check.True(w.WritesCheck.IsChecked == false && w.PageModel.WriteCard.Visibility == Visibility.Collapsed && Chosen.SequenceEqual(["2232"]), "off, only for this one");
            Check.True(w.ConnText.Text == "Connected" && w.PageModel.Facts.Children.Count > 0, "and still read");
            h.IgnoresCommands = false;
            w.WritesCheck.IsChecked = true;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "can be tried again");
            Check.True(!w.Notices.IsShown("writes"), "the message goes");
        });
    }

    [Test] static Task TheWiredNova3IsOnlyOpenedForIt()
    {
        var h = SimulatedHeadset.Demo("nova3");
        return Window("{}", h, async r =>
        {
            var w = r.Window;
            Check.True(r.Bus!.Touched.IsEmpty, "not opened");
            Check.True(w.WritesText.Text.Contains("can't back them up"), "says that there will be no backup: " + w.WritesText.Text);
            w.WritesCheck.IsChecked = true;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "controls", 8000);
            w.PageModel.WriteBox(0x37)!.SelectedIndex = 4;
            await Check.Eventually(() => w.PageModel.WriteStatus.Text.Contains("can't confirm it"), "honest about it");
            Check.True(Sent(h) == "3705" && w.PageModel.WriteBox(0x37)!.SelectedIndex == 4, "sent, and still chosen");
            int touched = r.Bus.Touched.Count;
            w.WritesCheck.IsChecked = false;
            await Check.Eventually(() => w.ConnText.Text == "Connected" && w.PageModel.WriteCard.Visibility == Visibility.Collapsed, "closed again");
            Check.Equal(touched, r.Bus.Touched.Count, "without opening it");
        });
    }

    [Test] static Task UnusedBandsArePutBackFromTheWindow()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        h.Replies["3200"] = WithUnusedBands("3200", 2, h);
        return Window("""{"ExperimentalWrites":["22A1"]}""", h, async r =>
        {
            var w = r.Window;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "on", 8000);
            w.PageModel.EqBox!.SelectedIndex = 1;
            await Check.Eventually(() => w.PageModel.WriteStatus.Text.Contains("Confirmed"), w.PageModel.WriteStatus.Text);
            await w.RestoreModelAsync();
            Check.Equal("Original settings restored.", w.WritesStatus.Text);
            Check.True(!w.ModelReading!.Eq![0].Enabled, "unused again");
        });
    }

    /// <summary>A backup that was edited by hand, or is damaged where nobody notices.</summary>
    [Test] static Task ABackupThatCannotBeSentIsExplained()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        var bad = new ModelBackup { Taken = new DateTime(2026, 12, 1), Eq = [.. HardwareEq.AsBands(new double[10]).Select(b => b with { Frequency = 5 })], Written = [ModelBackup.EqKey] };
        return WindowTests.Run("""{"ExperimentalWrites":["22A1"]}""", r =>
        {
            r.Station = null;
            r.Bus = new SimulatedBus(h);
            r.BeforeStart = () => File.WriteAllText(BackupFile(h), System.Text.Json.JsonSerializer.Serialize(bad));
        }, async r =>
        {
            var w = r.Window;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "on", 8000);
            await w.RestoreModelAsync();
            Check.True(w.WritesStatus.Text.StartsWith("Couldn't restore"), w.WritesStatus.Text);
            Check.True(w.WritesRestoreBtn.IsEnabled && h.Commands.All(c => c[0] is not (0x33 or 0xA7)), "can be tried again, and no curve was sent");
            r.Window.ForceClose();
            ForgetLog();
        });
    }

    [Test] static Task APresetBeyondTheRangeIsBroughtIntoIt()
    {
        var h = SimulatedHeadset.Demo("nova5");
        string preset = Path.Combine(Presets.PresetLibrary.MineDir, "TooMuch.json");
        return WindowTests.Run("""{"ExperimentalWrites":["2232"]}""", r =>
        {
            r.Station = null;
            r.Bus = new SimulatedBus(h);
            r.BeforeStart = () => { Directory.CreateDirectory(Presets.PresetLibrary.MineDir); File.WriteAllText(preset, """{"name":"TooMuch","gains":[25,-40,3.3,0,0,0,0,0,0,12]}"""); };
        }, async r =>
        {
            try
            {
                var w = r.Window;
                await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "on", 8000);
                w.PageModel.EqBox!.SelectedItem = "TooMuch";
                await Check.Eventually(() => w.PageModel.WriteStatus.Text == "EQ: TooMuch. Confirmed by the headset.", "sent");
                Check.True(w.ModelReading!.Eq!.Select(b => b.Gain).SequenceEqual([10, -10, 3.5, 0, 0, 0, 0, 0, 0, 10]), "as far as the headset goes");
            }
            finally { File.Delete(preset); }
        });
    }

    [Test] static Task AnErrorNobodyExpectedIsNotLeftAsSending()
    {
        var h = SimulatedHeadset.Demo("nova5");
        return Window("""{"ExperimentalWrites":["2232"]}""", h, async r =>
        {
            var w = r.Window;
            await Check.Eventually(() => w.PageModel.WriteCard.Visibility == Visibility.Visible, "on", 8000);
            var sidetone = Control(w.ConnectedModel!, "Sidetone");
            w.ChangeOnModel(sidetone with { Arguments = _ => throw new FormatException("made up") }, 5);
            await Check.Eventually(() => w.PageModel.WriteStatus.Text.StartsWith("Nothing was sent") && w.PageModel.WriteStatus.Text.Contains("made up"), "said");
            w.PageModel.WriteBox(0x39)!.SelectedIndex = 7;
            await Check.Eventually(() => w.PageModel.WriteStatus.Text == "Sidetone: 7 of 10. Confirmed by the headset.", "and the next one works");
        });
    }

    [Test] static Task AHeadsetThatIsOffIsNotSaidToKeepItsSettingsSecret()
    {
        var h = SimulatedHeadset.Demo("nova7gen2");
        h.Answer("B0 02 35 00 64 64 00 00 01 00");
        return WindowTests.Run("{}", r => { r.Station = null; r.Bus = new SimulatedBus(h); }, async r =>
        {
            var w = r.Window;
            await Check.Eventually(() => w.ConnText.Text == "Headset is off" && w.WritesCheck.IsEnabled, "off");
            w.WritesCheck.IsChecked = true;
            await Check.Eventually(() => w.WritesStatus.Text.StartsWith("On."), "allowed");
            Check.True(!w.WritesStatus.Text.Contains("can't report") && w.WritesStatus.Text.Contains("backed up once the headset is on"), w.WritesStatus.Text);
        });
    }

    [Test] static Task TheNovaProWirelessHasNoSuchSwitch() => WindowTests.Run("""{"ExperimentalWrites":["2232"]}""", _ => { }, async r =>
    {
        await r.Connected();
        r.Window.ShowPage(r.Window.TabSettings);
        await Ui.Idle();
        Check.True(!r.Window.WritesCard.IsVisible && r.Window.BackupCard.IsVisible, "it has its own backup and controls");
    });
}

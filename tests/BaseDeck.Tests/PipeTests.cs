using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using BaseDeck.Audio;
using BaseDeck.Device;

namespace BaseDeck.Tests;

internal static class PipeTests
{
    private static PipeCommand? Parse(string s) => PipeCommand.Parse(Encoding.UTF8.GetBytes(s));

    [Test] static void ValidCommands()
    {
        Check.Equal<PipeCommand?>(new PipeCommand.SetVolume(40), Parse("""{"type":"set","percent":40}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.SetVolume(40), Parse("""{"percent":39.6,"type":"set","extra":"ignored"}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.StepVolume(-2), Parse("""{"type":"step","delta":-2}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.Mute(true), Parse("""{"type":"mute","muted":true}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.SetNoise(NoiseMode.Transparency), Parse("""{"type":"setAnc","mode":"transparency"}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.SetSidetone(3), Parse("""{"type":"setSidetone","level":3}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.Get(), Parse("""{"type":"get"}"""));
        Check.Equal<PipeCommand?>(new PipeCommand.GetHeadset(), Parse(""" {"type":"getHeadset"} """));
    }

    [Test] static void MalformedOrOutOfRangeCommandsAreRefusedWhole()
    {
        string[] bad =
        [
            "", " ", "null", "42", "\"set\"", "[]", "{", "{}", "}{", "garbage", """{"type":42}""", """{"type":null}""", """{"type":"unknown"}""",
            """{"type":"set"}""", """{"type":"set","percent":"100"}""", """{"type":"set","percent":null}""", """{"type":"set","percent":true}""",
            """{"type":"set","percent":101}""", """{"type":"set","percent":-1}""", """{"type":"set","percent":5000}""", """{"type":"set","percent":1e999}""",
            """{"type":"set","percent":NaN}""", """{"type":"set","percent":[100]}""", """{"type":"set","percent":{"a":1}}""",
            """{"type":"set","percent":10,"percent":100}""", """{"type":"get","type":"set","percent":100}""", """{"type":"set","percent":100}{"type":"get"}""",
            """{"type":"step","delta":1e999}""", """{"type":"step","delta":1000}""", """{"type":"mute","muted":1}""", """{"type":"mute","muted":"true"}""",
            """{"type":"setAnc","mode":"loud"}""", """{"type":"setAnc","mode":2}""", """{"type":"setSidetone","level":1.5}""", """{"type":"setSidetone","level":4}""",
            """{"type":"setSidetone","level":-1}""", """{"type":"SET","percent":50}""", "{\"type\":\"set\",\"percent\":50,}", new string('{', 5000),
        ];
        foreach (var line in bad) Check.True(Parse(line) == null, "refused: " + line[..Math.Min(line.Length, 60)]);
        Check.True(PipeCommand.Parse([0xFF, 0xFE, 0x00, 0x7B]) == null, "not UTF-8");
    }

    private static NamedPipeClientStream Connect(string name)
    {
        var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        c.Connect(3000);
        return c;
    }

    private static string Name(string test) => $"{AppEnv.PipeName}.{test}";
    private static Task Write(Stream s, string text) => s.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

    [Test] static async Task ClientGetsSnapshotsThenReplies()
    {
        using var pipe = new VolumePipe(Name("snap"), (cmd, reply, done) => { reply("""{"type":"headset","ok":1}"""); done(); });
        pipe.Publish("headset", """{"type":"headset"}""");
        pipe.Publish("state", """{"type":"state","percent":5}""");
        using var c = Connect(Name("snap"));
        using var r = new StreamReader(c);
        Check.Equal("""{"type":"state","percent":5}""", await r.ReadLineAsync(), "state first");
        Check.Equal("""{"type":"headset"}""", await r.ReadLineAsync(), "then headset");
        await Write(c, "nonsense\n\r\n{\"type\":\"setAnc\",\"mode\":\"off\"}\r\n");
        Check.Equal("""{"type":"headset","ok":1}""", await r.ReadLineAsync(), "answered after a bad line");
    }

    [Test] static async Task ALineSplitAcrossWritesIsOneCommand()
    {
        var got = new ConcurrentQueue<PipeCommand>();
        using var pipe = new VolumePipe(Name("split"), (cmd, _, done) => { got.Enqueue(cmd); done(); });
        using var c = Connect(Name("split"));
        foreach (var part in new[] { "{\"type\":\"s", "et\",\"perc", "ent\":12}", "\n{\"type\":\"step\",\"delta\":3}\n" }) { await Write(c, part); await Task.Delay(20); }
        await Check.Eventually(() => got.Count == 2, "two commands");
        Check.Equal<PipeCommand>(new PipeCommand.SetVolume(12), got.First());
    }

    [Test] static async Task AnOversizedLineDropsOnlyThatClient()
    {
        var got = new ConcurrentQueue<PipeCommand>();
        using var pipe = new VolumePipe(Name("big"), (cmd, _, done) => { got.Enqueue(cmd); done(); });
        using var bad = Connect(Name("big"));
        try { await Write(bad, new string('x', 200_000)); } catch (IOException) { }
        using var good = Connect(Name("big"));
        await Write(good, "{\"type\":\"set\",\"percent\":1}\n");
        await Check.Eventually(() => got.Count == 1, "the other client still works");
    }

    [Test] static async Task AFloodIsDroppedNotQueuedForever()
    {
        int waiting = 0, most = 0;
        var release = new TaskCompletionSource();
        using var pipe = new VolumePipe(Name("flood"), (_, _, done) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref waiting));
            release.Task.ContinueWith(_ => { Interlocked.Decrement(ref waiting); done(); });
        });
        using var c = Connect(Name("flood"));
        await Write(c, string.Concat(Enumerable.Repeat("{\"type\":\"step\",\"delta\":1}\n", 5000)));
        await Task.Delay(300);
        Check.True(most <= VolumePipe.MaxQueued, $"at most {VolumePipe.MaxQueued} waiting, saw {most}");
        release.SetResult();
        await Check.Eventually(() => waiting == 0, "drained");
        most = 0;
        await Write(c, "{\"type\":\"step\",\"delta\":1}\n");
        await Check.Eventually(() => most == 1, "works again afterwards");
    }

    [Test] static async Task TheLastVolumeOfAFloodWins()
    {
        var ran = new System.Collections.Concurrent.ConcurrentQueue<PipeCommand>();
        var waiting = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var pipe = new VolumePipe(Name("last"), (cmd, _, done) => { ran.Enqueue(cmd); waiting.Enqueue(done); });
        using var c = Connect(Name("last"));
        await Write(c, string.Concat(Enumerable.Range(0, 2000).Select(i => $$"""{"type":"set","percent":{{i % 90}}}""" + "\n")) + "{\"type\":\"mute\",\"muted\":true}\n{\"type\":\"set\",\"percent\":33}\n");
        await Task.Delay(300);
        c.Dispose(); // a script that writes and leaves
        await Task.Delay(100);
        while (waiting.TryDequeue(out var done)) done();
        Check.True(ran.Count <= VolumePipe.MaxQueued + 2, $"{ran.Count} commands ran");
        Check.Equal(new PipeCommand.SetVolume(33), ran.Last(), "the last volume");
        Check.True(ran.Contains(new PipeCommand.Mute(true)), "and the last mute");
    }

    [Test] static async Task ClientsThatNeverReadDoNotBlockOthers()
    {
        using var pipe = new VolumePipe(Name("idle"), (_, _, done) => done());
        var idle = Enumerable.Range(0, 5).Select(_ => Connect(Name("idle"))).ToList();
        for (int i = 0; i < 2000; i++) pipe.Publish("state", $$"""{"type":"state","percent":{{i % 100}},"pad":"{{new string('x', 500)}}"}""");
        using var c = Connect(Name("idle"));
        using var r = new StreamReader(c);
        Check.True((await r.ReadLineAsync())!.Contains("\"percent\":99"), "the newest state");
        idle.ForEach(x => x.Dispose());
    }

    [Test] static async Task ServesAgainAfterAllConnectionsWereTaken()
    {
        using var pipe = new VolumePipe(Name("full"), (_, _, done) => done());
        pipe.Publish("state", "{}");
        var all = Enumerable.Range(0, 16).Select(_ => Connect(Name("full"))).ToList();
        await Task.Delay(200);
        all.ForEach(x => x.Dispose());
        await Task.Delay(1300);
        using var c = Connect(Name("full"));
        using var r = new StreamReader(c);
        Check.Equal("{}", await r.ReadLineAsync());
    }

    [Test] static async Task StateLineKeepsTheShapeOtherAppsRead()
    {
        var audio = new SimulatedAudio();
        using var b = new VolumeBridge(_ => Task.CompletedTask, audio, null, Name("shape"), a => a());
        b.SetEnabled(true);
        using var c = Connect(Name("shape"));
        using var r = new StreamReader(c);
        var before = JsonNode.Parse((await r.ReadLineAsync())!)!;
        Check.Equal(false, (bool)before["active"]!, "not active until the volume is known");
        Check.True(before["percent"] != null, "percent is always there (Lightswitch needs it)");
        b.OnHardwareVolume(28);
        JsonNode s;
        do s = JsonNode.Parse((await r.ReadLineAsync())!)!; while (!(bool)s["active"]!);
        Check.Equal("state,1,True,sim-out,50,False", $"{s["type"]},{s["version"]},{s["isDefault"]},{s["endpointId"]},{s["percent"]},{s["muted"]}".Replace("true", "True").Replace("false", "False"));
    }

    [Test] static void HeadsetLineLeavesOutWhatIsNotKnown()
    {
        var h = new HeadsetStatus();
        Check.Equal("""{"type":"headset","version":1,"station":false}""", h.ToJson());
        h.Station = true;
        h.SetPower(75, null, true, false);
        h.Noise = NoiseMode.Anc;
        Check.Equal("""{"type":"headset","version":1,"station":true,"headsetOn":true,"battery":75,"charging":false,"spare":null,"anc":"anc"}""", h.ToJson());
        h.SetPower(0, 100, false, false);
        Check.Equal("""{"type":"headset","version":1,"station":true,"headsetOn":false,"spare":100}""", h.ToJson());
    }

    [Test] static async Task SetAncAndSetSidetoneFloodRespectsBackpressureAndCoalesces()
    {
        var audio = new SimulatedAudio();
        int inFlight = 0, maxInFlight = 0;
        var seen = new ConcurrentQueue<PipeCommand>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var bridge = new VolumeBridge(_ => Task.CompletedTask, audio, null, Name("ancflood"), a => a());
        bridge.HeadsetCommand += async (cmd, reply) =>
        {
            int cur = Interlocked.Increment(ref inFlight);
            int prev;
            do { prev = Volatile.Read(ref maxInFlight); } while (cur > prev && Interlocked.CompareExchange(ref maxInFlight, cur, prev) != prev);
            seen.Enqueue(cmd);
            try { await gate.Task; }
            finally { Interlocked.Decrement(ref inFlight); }
            reply("""{"type":"headset","version":1,"station":true}""");
        };

        using var c = Connect(Name("ancflood"));
        var flood = new StringBuilder();
        for (int i = 0; i < 300; i++)
            flood.Append(i % 2 == 0 ? "{\"type\":\"setAnc\",\"mode\":\"anc\"}\n" : "{\"type\":\"setAnc\",\"mode\":\"off\"}\n");
        flood.Append("{\"type\":\"setAnc\",\"mode\":\"transparency\"}\n");
        flood.Append("{\"type\":\"setSidetone\",\"level\":3}\n");
        await Write(c, flood.ToString());
        await Task.Delay(250);

        Check.True(Volatile.Read(ref maxInFlight) <= VolumePipe.MaxQueued, $"in-flight headset commands bounded by MaxQueued ({VolumePipe.MaxQueued}), saw {Volatile.Read(ref maxInFlight)}");
        Check.True(Volatile.Read(ref inFlight) > 0, "async headset commands actually hold VolumePipe slots until completion");

        gate.SetResult();
        await Check.Eventually(() => Volatile.Read(ref inFlight) == 0 && seen.Contains(new PipeCommand.SetSidetone(3)), "all coalesced commands drained", 5000);
        Check.True(seen.Count <= VolumePipe.MaxQueued + 4, $"flood coalesced cleanly ({seen.Count} dispatched for 302 lines)");
        Check.Equal<PipeCommand>(new PipeCommand.SetNoise(NoiseMode.Transparency), seen.OfType<PipeCommand.SetNoise>().Last(), "last setAnc won");
        Check.Equal<PipeCommand>(new PipeCommand.SetSidetone(3), seen.OfType<PipeCommand.SetSidetone>().Last(), "last setSidetone won");
    }

    [Test] static Task WindowPipeSetAncFloodCoalescesHidWritesAndRestoresLoading() => WindowTests.Run("{}", _ => { }, async r =>
    {
        await r.Connected();
        var (w, s) = (r.Window, r.Station!);
        s.WriteMs = 20;
        s.Written.Clear();

        using (var c = Connect(AppEnv.PipeName))
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 120; i++)
                sb.Append(i % 2 == 0 ? "{\"type\":\"setAnc\",\"mode\":\"anc\"}\n" : "{\"type\":\"setAnc\",\"mode\":\"off\"}\n");
            sb.Append("{\"type\":\"setAnc\",\"mode\":\"transparency\"}\n");
            for (int i = 0; i < 120; i++)
                sb.Append($$"""{"type":"setSidetone","level":{{i % 3}}}""" + "\n");
            sb.Append("{\"type\":\"setSidetone\",\"level\":3}\n");
            await Write(c, sb.ToString());
            await Check.Eventually(() => s.Noise == (int)NoiseMode.Transparency && s.Sidetone == 3, "final setAnc and setSidetone applied to hardware", 8000);
        }

        int ancWrites = s.Written.Count(x => x.Payload[0] == StationProtocol.Noise);
        int sidetoneWrites = s.Written.Count(x => x.Payload[0] == StationProtocol.Sidetone);
        Check.True(ancWrites <= 8, $"setAnc flood coalesced HID writes (saw {ancWrites} for 121 commands)");
        Check.True(sidetoneWrites <= 8, $"setSidetone flood coalesced HID writes (saw {sidetoneWrites} for 121 commands)");
        Check.True(w.NcTr.IsChecked == true && w.St3.IsChecked == true, "UI matches final pipe commands");

        // Verify _loading is never left stuck even if an unexpected PipeCommand reaches OnHeadsetCommandAsync.
        await w.OnHeadsetCommandAsync(new PipeCommand.Get(), _ => { });
        w.St1.IsChecked = true;
        await Check.Eventually(() => s.Sidetone == 1, "_loading restored cleanly so UI writes still work", 4000);
    });
}

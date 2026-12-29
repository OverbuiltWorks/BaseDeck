using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using BaseDeck.Eq;
using BaseDeck.Presets;

namespace BaseDeck.Tests;

internal static class PresetTests
{
    private const string Sonar = """
        {"data":{"name":"Shared one","data":{"parametricEQ":{"enabled":true,
          "filter1":{"enabled":true,"type":"peakingEQ","frequency":1000,"gain":6,"qFactor":1.4},
          "filter2":{"enabled":false,"type":"peakingEQ","frequency":2000,"gain":9,"qFactor":1},
          "filter3":{"enabled":true,"type":"lowShelving","frequency":"100","gain":-3.5,"qFactor":0.7}}}}}
        """;

    private static void Fresh() { if (Directory.Exists(PresetLibrary.DataDir)) Directory.Delete(PresetLibrary.DataDir, true); Directory.CreateDirectory(PresetLibrary.DataDir); }
    private static string Link(string target) => "https://www.steelseries.com/deeplink/gg/sonar/config/v1/import?url=" + Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(target)));
    private const string Cdn = "https://community-configs.steelseriescdn.com/v1/abc";

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<Uri> Asked = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Asked.Add(r.RequestUri!); return Task.FromResult(answer(r)); }
    }

    [Test] static void AFileInUseForAMomentIsStillReplaced()
    {
        string file = Path.Combine(Path.GetTempPath(), $"basedeck-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "old");
        var scanner = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Run(async () => { await Task.Delay(30); scanner.Dispose(); });
        PresetLibrary.WriteAllTextAtomic(file, "new");
        Check.Equal("new", File.ReadAllText(file), "content");
        File.Delete(file);
    }

    [Test] static void BuiltInPresetsAreModestAndDistinct()
    {
        var all = BuiltInPresets.All;
        Check.Equal(all.Count, all.Select(p => p.Name).Distinct().Count(), "names");
        foreach (var p in all)
        {
            Check.Equal(10, p.HardwareGains.Length, p.Name);
            Check.True(p.HardwareGains.All(g => HardwareEq.Quantize(g) == g), $"{p.Name}: half-decibel steps");
            double max = HardwareEq.AnalysisFrequencies().Max(f => HardwareEq.ResponseDb(p.HardwareGains, f));
            Check.True(max <= 5, $"{p.Name}: boosts {max:0.0} dB");
            Check.True(p.HardwareGains.Any(g => g != 0) && p.Description?.Length is > 0 and < 50, $"{p.Name}: does something and says what");
            foreach (var q in all) if (q != p) Check.True(!q.HardwareGains.SequenceEqual(p.HardwareGains), $"{p.Name} = {q.Name}");
        }
    }

    [Test] static void SonarPresetsParseBareAndWrapped()
    {
        var wrapped = EqPreset.ParseSonar(JsonNode.Parse(Sonar)!);
        var bare = EqPreset.ParseSonar(JsonNode.Parse(Sonar)!["data"]!["data"]!);
        Check.True(wrapped.SequenceEqual(bare), "same bands");
        Check.Equal("Peaking 1000 6 1.4,LowShelf 100 -3.5 0.7", string.Join(",", wrapped.Select(b => FormattableString.Invariant($"{b.Type} {b.Frequency} {b.Gain} {b.Q}"))));
        Check.Equal(0, EqPreset.ParseSonar(JsonNode.Parse("""{"parametricEQ":{"enabled":false,"filter1":{"gain":5}}}""")!).Count, "switched off");
    }

    [Test] static void DamagedNumbersAreLimited()
    {
        var b = EqPreset.ParseSonar(JsonNode.Parse("""{"parametricEQ":{"filter1":{"type":"peakingEQ","frequency":1e9,"gain":1e5,"qFactor":0},"filter2":{"frequency":null,"gain":"x","qFactor":[1]}}}""")!);
        Check.Equal(2, b.Count);
        Check.True(HardwareEq.Fit(b).All(double.IsFinite), "fit is finite");
        Check.True(b[0] is { Gain: 24, Frequency: 24000, Q: 0.05 } && b[1] is { Gain: 0, Frequency: 1000 }, "limited");
    }

    [Test] static void UnknownFiltersAreLeftOutAndNamed()
    {
        var skipped = new List<string>();
        var b = EqPreset.ParseSonar(JsonNode.Parse("""{"parametricEQ":{"filter1":{"type":"tiltShelf","gain":9},"filter2":{"gain":2}}}""")!, skipped);
        Check.True(b.Count == 1 && b[0].Type == FilterType.Peaking && skipped.SequenceEqual(["tiltShelf"]), "one left out");
    }

    [Test] static void UnreadableFilesAreNamedAndDoNotStopTheOthers()
    {
        Fresh();
        PresetLibrary.SaveMine("Good", new double[10]);
        string[] bad = ["", "{", "[]", "null", "5", """{"gains":[1,2,3]}""", """{"gains":[1,2,3,4,5,6,7,8,9,"x"]}""", """{"gains":[1,2,3,4,5,6,7,8,9,1e999]}""", """{"gains":[1,2,3,4,5,6,7,8,9,null]}""", """{"sonar":[]}""", """{"sonar":{"parametricEQ":3}}""", """{"name":"a","name":"b","gains":[]}"""];
        for (int i = 0; i < bad.Length; i++) File.WriteAllText(Path.Combine(PresetLibrary.MineDir, $"bad{i:00}.json"), bad[i]);
        var lib = new PresetLibrary();
        Check.Equal(1, lib.LoadAll().Count(p => p.Source == PresetSource.Mine), "readable presets");
        Check.Equal(bad.Length, lib.Unreadable.Count, "reported");
        Fresh();
    }

    [Test] static void PresetsFromOlderVersionsStillLoad()
    {
        var plain = PresetLibrary.ParseMine("""{"name":"Old","gains":[1,2,3,4,5,-1,-2,-3,-4,-5.5]}""", "Old.json");
        Check.Equal("My presets|Old", plain.Key);
        Check.Equal(-5.5, plain.HardwareGains[9]);
        var imported = PresetLibrary.ParseMine("""{"sonar":{"parametricEQ":{"enabled":true,"filter1":{"enabled":true,"type":"peakingEQ","frequency":1000,"gain":6,"qFactor":1.4}}}}""", "x/Imported.json");
        Check.Equal("Imported", imported.Name);
        Check.Near(6, imported.HardwareGains[5], 0.5, "1 kHz");
    }

    [Test] static void SavingReplacesTheSameNameAndImportsNever()
    {
        Fresh();
        var a = PresetLibrary.SaveMine("Same", [1, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        var b = PresetLibrary.SaveMine("same", new double[10]);
        Check.Equal(a.FilePath, b.FilePath, "file");
        var c = PresetLibrary.ImportSonar(Sonar);
        var d = PresetLibrary.ImportSonar(Sonar);
        Check.Equal("Shared one,Shared one (2)", $"{c.Name},{d.Name}");
        foreach (var n in new[] { "CON", "a/b:c*?", "..", " ", new string('x', 300) })
        {
            var f = PresetLibrary.SaveMine(n, new double[10]).FilePath!;
            Check.True(Path.GetDirectoryName(f) == PresetLibrary.MineDir && File.Exists(f), n);
        }
        Fresh();
    }

    [Test] static void SharedTextComesBackTheSame()
    {
        var random = new Random(3);
        foreach (var p in BuiltInPresets.All.Select(p => (p.Name, p.HardwareGains)).Concat(Enumerable.Range(0, 200).Select(i => ($"R {i}", Enumerable.Range(0, 10).Select(_ => random.Next(-20, 21) / 2.0).ToArray()))))
        {
            var text = ShareText.Write(p.Item1, p.Item2);
            foreach (var around in new[] { text, $"try this: {text} it's great, 10/10", $"> {text.Replace('-', '\u2212')}\r\n2 people liked this", text.Replace("\": ", "\u201D: ").Replace("EQ \"", "EQ \u201C") })
            {
                var r = ShareText.Read(around);
                Check.True(r?.Gains != null, "found in: " + around);
                Check.Equal(p.Item1, r!.Name!, "name");
                Check.True(r.Gains!.SequenceEqual(p.Item2), around);
            }
        }
        Check.Equal("BaseDeck EQ \"Footsteps\": -5 -4 -2.5 0 +0.5 0 +2 +3 +1 -1 dB (32 Hz to 16 kHz)", ShareText.Write("Footsteps", [-5, -4, -2.5, 0, 0.5, 0, 2, 3, 1, -1]));
    }

    [Test] static void OtherWaysToWriteTenLevels()
    {
        double[] want = [1, 2, 3, 4, 5, -1, -2, -3, -4, -5.5];
        foreach (var s in new[] { "1 2 3 4 5 -1 -2 -3 -4 -5.5", "1, 2, 3, 4, 5, -1, -2, -3, -4, -5.5", "+1/+2/+3/+4/+5/-1/-2/-3/-4/-5.5", "1 dB, 2 dB, 3 dB, 4 dB, 5 dB, -1 dB, -2 dB, -3 dB, -4 dB, -5.5 dB", "1|2|3|4|5|-1|-2|-3|-4|-5.5" })
            Check.True(ShareText.Read(s)?.Gains?.SequenceEqual(want) == true, s);
        foreach (var s in new[] { null, "", "hello", "1 2 3", "32 64 125 250 500 1000 2000 4000 8000 16000", "call 01 23 45 67 89 10 11 12 13 14", "{", "{}", "[1,2]", "{\"gains\":[1]}", "https://www.steelseries.com/", new string('1', 200_000), "Filter 1: OFF PK Fc 100 Hz Gain 3 dB Q 1", "GraphicEQ: 1 2" })
            Check.True(ShareText.Read(s) == null, "nothing in: " + (s?.Length > 60 ? s[..60] : s));
    }

    [Test] static void CommasAreReadTheWayTheyWereMeant()
    {
        double[] want = [-5, -4, -2.5, 0, 0.5, 0, 2, 3, 1, -1];
        foreach (var s in new[] { "-5,-4,-2.5,0,0.5,0,2,3,1,-1", "-5,0 -4,0 -2,5 0 0,5 0 2 3 1 -1", "-5,0; -4,0; -2,5; 0; 0,5; 0; 2; 3; 1; -1", "-5,0, -4,0, -2,5, 0, 0,5, 0, 2, 3, 1, -1", "-5, -4, -2.5, 0, 0.5, 0, 2, 3, 1, -1" })
            Check.Equal(string.Join(" ", want), string.Join(" ", ShareText.Read(s)?.Gains ?? []), s);
        Check.Equal("1 2 3 4 5 6 0 1 2 3", string.Join(" ", ShareText.Read("1,2,3,4,5,6,0,1,2,3")?.Gains ?? []), "whole numbers");
        Check.Equal("A, b", ShareText.Read("BaseDeck EQ \"A, b\": -5,0 -4,0 -2,5 0 0,5 0 2 3 1 -1 dB")?.Name ?? "", "the name keeps its comma");

        string Band(string s) => string.Join(",", (ShareText.Read(s)?.Bands ?? []).Select(b => FormattableString.Invariant($"{b.Frequency} {b.Gain} {b.Q}")));
        Check.Equal("1000 -3.5 1.41", Band("Filter 1: ON PK Fc 1,000 Hz Gain -3.5 dB Q 1.41"), "a thousand");
        Check.Equal("50 -10 2.5", Band("Filter 1: ON PK Fc 50,0 Hz Gain -10,0 dB Q 2,50"), "decimal commas");
        Check.Equal("12500 2 1", Band("Filter 1: ON PK Fc 12,500 Hz Gain 2 dB Q 1"));
        Check.Equal("1500 2 1", Band("Filter 1: ON PK Fc 1,5 kHz Gain 2 dB Q 1"));
        Check.Equal("1250 2 1", Band("Filter 1: ON PK Fc 1,250 kHz Gain 2 dB Q 1"), "with a k it is a decimal comma");
    }

    [Test] static void LinksAreFoundInsideAMessage()
    {
        var link = Link(Cdn);
        foreach (var s in new[] { $"<{link}>", $"[Footsteps]({link})", $"Take {link}.", $"({link}), it's good", $"\"{link}\"", $"**{link}**", $"{link}, or not", $"Is it {link}?" })
            Check.Equal(link, ShareText.Read(s)?.Link ?? "nothing", s);
    }

    [Test] static void RenamingChangesNothingButTheName()
    {
        Fresh();
        var p = PresetLibrary.ImportSonar(Sonar);
        var before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p.FilePath!))!.AsObject();
        before["added"] = "by a newer version";
        File.WriteAllText(p.FilePath!, before.ToJsonString());
        var q = PresetLibrary.Rename(p, "Mine now");
        Check.True(q.Name == "Mine now" && q.FilePath == p.FilePath && q.HardwareGains.SequenceEqual(p.HardwareGains), "the same sound in the same file");
        var after = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p.FilePath!))!.AsObject();
        before["name"] = "Mine now";
        Check.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before, after), "everything else is still there: " + after.ToJsonString());
        File.WriteAllText(p.FilePath!, "damaged");
        Check.Throws<FormatException>(() => PresetLibrary.Rename(p, "No"), "not a preset any more");
        Check.Equal("damaged", File.ReadAllText(p.FilePath!), "left alone");
        Fresh();
    }

    [Test] static void AutoEqAndEqualizerApoTextIsRead()
    {
        var p = ShareText.Read("Preamp: -6.2 dB\r\nFilter 1: ON LSC Fc 105 Hz Gain 4.5 dB Q 0.70\r\nFilter 2: ON PK Fc 1.5 kHz Gain -3.0 dB Q 1.41\nFilter 3: OFF PK Fc 3000 Hz Gain 9 dB Q 1\nFilter 4: ON HSC Fc 10000 Hz Gain -2 dB Q 0.70\nFilter 5: ON IIR Fc 50 Hz\nFilter 6: ON PK Fc 200 Hz Gain 1 dB BW Oct 1")!;
        Check.Equal("LowShelf 105 4.5 0.7,Peaking 1500 -3 1.41,HighShelf 10000 -2 0.7,Peaking 200 1 1.41", string.Join(",", p.Bands!.Select(b => FormattableString.Invariant($"{b.Type} {b.Frequency} {b.Gain} {b.Q:0.##}"))));
        Check.Equal("IIR", string.Join(",", p.Skipped), "left out");
        // A graphic curve: +6 dB below 100 Hz, with the usual offset of the whole curve.
        var g = ShareText.Read("GraphicEQ: " + string.Join("; ", HardwareEq.AnalysisFrequencies(60).Select(f => FormattableString.Invariant($"{f:0} {(f < 100 ? 0 : -6)}"))))!.Gains!;
        Check.True(g[0] - g[5] is > 4 and < 8 && Math.Abs(g[5] - g[8]) <= 1, "bass above the rest: " + string.Join(" ", g));
    }

    /// <summary>The Import button looks at the clipboard by itself, so whatever is there must not hold up the window.</summary>
    [Test] static void AnyTextIsReadAtOnce()
    {
        static string Spread(string gap) => string.Join(gap, Enumerable.Repeat("1", 9)) + gap + "x";
        ShareText.Read("warm up 1 2 3");
        foreach (var (what, text) in new[]
        {
            ("nine numbers, 8 spaces apart", Spread("        ")), ("20 spaces apart", Spread(new(' ', 20))), ("8 tabs apart", Spread(new('\t', 8))),
            ("a table", string.Join("\r\n", Enumerable.Repeat(string.Join("       ", 12, 3, 45, 6, 78, 9, 10, 11, 12), 40))),
            ("empty lines", new string('\n', 99_000) + "x"), ("spaces", new string(' ', 99_000) + "x"), ("digits", new string('1', 99_000)), ("quotation marks", new string('"', 90_000) + " 1 2 3 4 5 6 7 8 9 10"),
            ("Filter and spaces", "Filter " + new string(' ', 99_000)), ("a filter and spaces", "Filter 1: ON PK " + new string(' ', 90_000)),
            ("a log", string.Concat(Enumerable.Repeat("2026-12-01 12:00:01.123  INFO  something 1, 2, 3 happened\r\n", 1600))),
        })
        {
            var reading = new Thread(() => ShareText.Read(text)) { IsBackground = true };
            reading.Start();
            Check.True(reading.Join(2000), what + " takes less than two seconds");
        }
        foreach (var ten in new[] { Spread("        ").Replace("x", "1"), Spread("\t\t").Replace("x", "1"), Spread(" , ").Replace("x", "1"), Spread(" dB / ").Replace("x", "1") })
            Check.Equal(10, ShareText.Read(ten)?.Gains?.Count(g => g == 1) ?? 0, $"levels in \"{ten}\"");
        Check.Equal(2, ShareText.Read("\r\n\r\n  Filter  1 :  ON PK Fc 100 Hz Gain 1 dB Q 1\r\n\r\n\tFilter: ON PK Fc 200 Hz Gain 1 dB Q 1")?.Bands?.Count ?? 0, "filters after empty lines");
    }

    [Test] static async Task PastedPresetsAreSavedUnderAFreeName()
    {
        Fresh();
        var ten = ShareText.Read(ShareText.Write("Footsteps", [1, 0, 0, 0, 0, 0, 0, 0, 0, 0]))!;
        var a = await PresetLibrary.ImportAsync(ten);
        var b = await PresetLibrary.ImportAsync(ten, " Footsteps ");
        Check.Equal("Footsteps,Footsteps (2)", $"{a.Name},{b.Name}");
        var apo = await PresetLibrary.ImportAsync(ShareText.Read("Filter 1: ON PK Fc 1000 Hz Gain 6 dB Q 1.4")!, "From AutoEq");
        var again = new PresetLibrary().LoadAll().Single(p => p.Name == "From AutoEq");
        Check.True(again.Parametric!.SequenceEqual(apo.Parametric!) && again.HardwareGains[5] is >= 5 and <= 7, "read back");
        var file = ShareText.Read(File.ReadAllText(again.FilePath!))!;
        Check.True(file.Name == "From AutoEq" && file.Bands!.SequenceEqual(apo.Parametric!), "a preset file can be passed on");
        var link = await PresetLibrary.ImportAsync(ShareText.Read("look: " + Link(Cdn))!, null, new Server(_ => new(HttpStatusCode.OK) { Content = new StringContent(Sonar) }));
        Check.Equal("Shared one", link.Name);
        Fresh();
    }

    [Test] static async Task NamesFromOutsideAreOneShortLine()
    {
        Fresh();
        string Named(string name, string rest) => "{\"name\":" + System.Text.Json.JsonSerializer.Serialize(name) + "," + rest + "}";
        const string gains = "\"gains\":[1,1,1,1,1,1,1,1,1,1]", curve = "\"parametricEQ\":{\"enabled\":true,\"filter1\":{\"enabled\":true,\"type\":\"peakingEQ\",\"frequency\":1000,\"gain\":3,\"qFactor\":1}}";
        var link = PresetLibrary.ImportSonar(Named("Best\r\n\n\tEQ\u2028ever", curve));
        Check.Equal("Best EQ ever", link.Name);
        var pasted = ShareText.Read(Named(string.Concat(Enumerable.Repeat("Best EQ\n", 3000)), gains))!;
        Check.True(pasted.Name!.Length <= 60 && !pasted.Name.Contains('\n'), "in the Import dialog");
        var one = await PresetLibrary.ImportAsync(pasted);
        var two = await PresetLibrary.ImportAsync(pasted);
        var all = new PresetLibrary().LoadAll().Where(p => p.Source == PresetSource.Mine).Select(p => p.Name).ToList();
        Check.True(all.Count == 3 && all.Contains(one.Name) && all.Contains(two.Name) && one.Name + " (2)" == two.Name, "read back, and still different: " + string.Join(" | ", all));
        Check.True((await PresetLibrary.ImportAsync(pasted, new string('n', 300))).Name.Length == 60, "also the name of a file");
        Check.Equal(59, PresetLibrary.NewName(new string('n', 59) + "\U0001F3A7").Length, "no half of an emoji");
        Check.Equal("Imported preset", (await PresetLibrary.ImportAsync(pasted, "\u0001\r\n\t\u2028 ")).Name, "control-only name falls back cleanly in ImportAsync");
        Check.Equal("Imported preset (2)", PresetLibrary.ImportSonar(Named("ignored", curve), "\u0001\r\n\t\u2028 ").Name, "control-only name falls back cleanly in ImportSonar");
        // Such a file can have been there before. What only has two spaces keeps them: favourites and games look for the name.
        File.WriteAllText(Path.Combine(PresetLibrary.MineDir, "old.json"), Named("Old\none  " + new string('x', 24000), gains));
        Check.True(new PresetLibrary().LoadAll().Any(p => p.Name.StartsWith("Old one  xx") && p.Name.Length == 100), "an existing file");
        Fresh();
    }

    [Test] static void OnlySteelSeriesLinksAreAccepted()
    {
        Check.Equal(Cdn, PresetLibrary.ShareLinkTarget("  " + Link(Cdn) + "\n").ToString());
        string[] bad = ["", "hello", "https://www.steelseries.com/", Link("http://community-configs.steelseriescdn.com/a"), Link("https://evil.example/a"), Link("https://community-configs.steelseriescdn.com.evil.example/a"),
            Link("https://community-configs.steelseriescdn.com:8443/a"), Link("https://user@community-configs.steelseriescdn.com/a"), Link("https://user@evil.example/community-configs.steelseriescdn.com"), Link("file:///c:/x"), "https://www.steelseries.com/x?url=%%%", "https://www.steelseries.com/x?url=abc!"];
        foreach (var l in bad) Check.Throws<FormatException>(() => PresetLibrary.ShareLinkTarget(l), l);
    }

    [Test] static async Task ShareLinksImportAndFailuresAreExplained()
    {
        Fresh();
        static HttpResponseMessage Text(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s) };
        var p = await PresetLibrary.ImportShareLinkAsync(Link(Cdn), new Server(_ => Text(Sonar)));
        Check.Equal("Shared one", p.Name);
        Check.True(new PresetLibrary().LoadAll().Any(x => x.Key == p.Key), "saved");

        var moved = new Server(_ => new(HttpStatusCode.Redirect) { Headers = { Location = new("https://evil.example/x") } });
        async Task Fails(string expect, HttpMessageHandler h)
        {
            try { await PresetLibrary.ImportShareLinkAsync(Link(Cdn), h); throw new Exception("imported"); }
            catch (FormatException e) { Check.True(e.Message.Contains(expect), $"\"{e.Message}\" mentions \"{expect}\""); }
        }
        await Fails("redirects away", moved);
        Check.Equal(1, moved.Asked.Count, "requests; the other server wasn't asked");
        await Fails("no longer shared", new Server(_ => new(HttpStatusCode.NotFound)));
        await Fails("Try again later", new Server(_ => new(HttpStatusCode.InternalServerError)));
        await Fails("internet connection", new Server(_ => throw new HttpRequestException("no such host")));
        await Fails("didn't return a Sonar EQ preset", new Server(_ => Text("[1]")));
        await Fails("damaged", new Server(_ => Text("<html>")));
        await Fails("no EQ curve", new Server(_ => Text("{}")));
        await Fails("can't be reached", new Server(_ => Text(new string(' ', 2 << 20))));
        Fresh();
    }

    [Test] static async Task AStrangeCharacterSetDoesNotStopAnImport()
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes("""{"name":"Größe","data":{"parametricEQ":{"enabled":true,"filter1":{"enabled":true,"type":"peakingEQ","frequency":1000,"gain":3,"qFactor":1}}}}"""));
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=no-such-thing");
        var p = await PresetLibrary.ImportShareLinkAsync(Link(Cdn), new Server(_ => new(HttpStatusCode.OK) { Content = content }));
        Check.Equal("Größe", p.Name, "read as UTF-8, which JSON always is");
    }
}

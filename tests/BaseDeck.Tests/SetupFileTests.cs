using System.IO;
using System.Runtime.InteropServices;
using BaseDeck.SetupFile;

namespace BaseDeck.Tests;

/// <summary>The one-file download: packing, unpacking and saying why not.</summary>
internal static class SetupFileTests
{
    private sealed class Folder : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("BaseDeck-setupfile-").FullName;
        public string this[string name] => Path.Combine(Root, name);
        public void Dispose() => Directory.Delete(Root, true);

        public (string Packed, string Sha256) Pack(string name)
        {
            Payload.Pack(this[name], this[name + ".packed"]);
            using var s = File.OpenRead(this[name + ".packed"]);
            return (this[name + ".packed"], Payload.Sha256(s));
        }
    }

    [Test] static void ThePackedProgramComesBackExactly()
    {
        using var f = new Folder();
        var noise = new byte[3_000_000];
        new Random(1).NextBytes(noise);
        Directory.CreateDirectory(f[@"in\cs\deep"]);
        File.WriteAllBytes(f[@"in\noise.dll"], noise); // can't be made smaller
        File.WriteAllBytes(f[@"in\zeros.dll"], new byte[70_000_000]); // over the edge of a block
        File.WriteAllText(f[@"in\cs\deep\Größe ü.txt"], "x");
        File.WriteAllText(f[@"in\empty.txt"], "");
        File.WriteAllText(f[@"in\empty.txt"] + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        var (packed, sha) = f.Pack("in");
        Check.True(new FileInfo(packed).Length < 3_200_000, "made smaller");

        using var s = File.OpenRead(packed);
        long size = 0;
        double last = 0;
        Payload.Unpack(s, sha.ToUpperInvariant() + "\r\n", f["out"], n => { size = n; Check.True(!Directory.Exists(f["out"]) || !Directory.EnumerateFileSystemEntries(f["out"]).Any(), "told before anything is written"); }, p => { Check.True(p >= last && p <= 1, "progress goes up"); last = p; return true; });
        Check.Equal(73_000_001L, size, "size");
        Check.True(last > 0.9, "up to the end");
        Check.Equal("cs\\deep\\Größe ü.txt,empty.txt,noise.dll,zeros.dll", string.Join(",", Directory.GetFiles(f["out"], "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(f["out"], x)).Order(StringComparer.Ordinal)));
        Check.True(File.ReadAllBytes(f[@"out\noise.dll"]).AsSpan().SequenceEqual(noise) && File.ReadAllBytes(f[@"out\zeros.dll"]).All(b => b == 0), "contents");
        Check.True(!InstallTests.IsMarkedAsDownload(f[@"out\empty.txt"]), "no mark of a download");
        Check.Throws<IOException>(() => Payload.Unpack(s, sha, f["out"], null!, null!), "never into a folder that is there already");
    }

    [Test] static void TheSameFilesGiveTheSamePack()
    {
        using var f = new Folder();
        foreach (var n in new[] { "a", "b" })
        {
            Directory.CreateDirectory(f[n]);
            File.WriteAllText(f[n + @"\1.txt"], "one");
            File.WriteAllText(f[n + @"\2.txt"], "two");
            File.SetLastWriteTime(f[n + @"\1.txt"], new DateTime(2020 + n[0] % 5, 1, 1));
        }
        Check.Equal(f.Pack("a").Sha256, f.Pack("b").Sha256);
    }

    [Test] static void ADamagedDownloadIsNotUnpacked()
    {
        using var f = new Folder();
        Directory.CreateDirectory(f["in"]);
        File.WriteAllText(f[@"in\a.txt"], new string('a', 5000));
        var (packed, sha) = f.Pack("in");
        var bytes = File.ReadAllBytes(packed);
        bytes[^20] ^= 1;
        foreach (var (what, data) in new[] { ("one bit", bytes), ("cut off", bytes[..^30]), ("empty", []) })
        {
            Check.Throws<InvalidDataException>(() => Payload.Unpack(new MemoryStream(data), sha, f["out"], _ => throw new Exception("looked at before it was checked"), null!), what);
            Check.True(!Directory.Exists(f["out"]), what + ": nothing was written");
        }
        // And if the checksum had been made from the damaged data, it still ends with a message instead of a wrong program.
        Check.Throws<InvalidDataException>(() => Payload.Unpack(new MemoryStream(bytes[..^30]), Payload.Sha256(new MemoryStream(bytes[..^30])), f["out"], null!, null!), "cut off, with its own checksum");
    }

    [Test] static void NamesCannotLeadOutOfTheFolder()
    {
        const string root = @"C:\Temp\x\";
        foreach (var good in new[] { "a.dll", @"cs\a.dll", @"cs\deep\Größe ü.txt", ".gitignore" }) Check.Equal(root + good, Payload.SafePath(root, good));
        foreach (var bad in new[] { "", @"..\a.dll", @"cs\..\..\a.dll", @"C:\Windows\a.dll", @"\a.dll", @"\\server\share\a.dll", "a.dll:stream", "a/b.dll", @"cs\", @"a.\b.dll", "a.dll ", "a\0b", @"cs\\a.dll", new string('a', 300) })
            Check.Throws<InvalidDataException>(() => Payload.SafePath(root, bad), $"\"{bad}\" is refused");
    }

    [Test] static void ClosingTheWindowStopsTheUnpacking()
    {
        using var f = new Folder();
        Directory.CreateDirectory(f["in"]);
        File.WriteAllBytes(f[@"in\a.dll"], new byte[10_000_000]);
        var (packed, sha) = f.Pack("in");
        using var s = File.OpenRead(packed);
        Check.Throws<OperationCanceledException>(() => Payload.Unpack(s, sha, f["out"], null!, p => p < 0.5), "stopped");
    }

    [Test] static void NothingIsLoadedFromTheDownloadFolder()
    {
        // tools/Test-Release.ps1 tries it with the real file. This one is for those who add a call to Windows and forget it.
        foreach (var t in typeof(Payload).GetNestedTypes(System.Reflection.BindingFlags.NonPublic).Append(typeof(Payload)))
            foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).Where(m => m.Attributes.HasFlag(System.Reflection.MethodAttributes.PinvokeImpl)))
                Check.True(m.GetCustomAttributes(typeof(DefaultDllImportSearchPathsAttribute), false) is [DefaultDllImportSearchPathsAttribute { Paths: DllImportSearchPath.System32 }], m.Name);
    }

    [Test] static void WhereItCannotRunItSaysWhy()
    {
        Check.Equal(null, Rules.WhyNot(26200, Rules.X64, forArm: false), "Windows 11");
        Check.Equal(null, Rules.WhyNot(18362, Rules.X64, forArm: false), "Windows 10 version 1903");
        Check.Equal(null, Rules.WhyNot(26100, Rules.Arm64, forArm: true), "Windows 11 on ARM");
        Check.Equal(null, Rules.WhyNot(26100, Rules.Arm64, forArm: false), "Windows 11 on ARM runs the x64 one too");
        Check.True(Rules.WhyNot(17763, Rules.X64, false)!.Contains("older Windows"), "too old");
        Check.True(Rules.WhyNot(0, Rules.X64, false)!.Contains("older Windows"), "Windows 8");
        Check.True(Rules.WhyNot(19045, Rules.X86, false)!.Contains("64-bit"), "32-bit Windows");
        Check.True(Rules.WhyNot(19045, Rules.Arm64, false)!.Contains("arm64"), "Windows 10 on ARM needs the other one");
        Check.True(Rules.WhyNot(26200, Rules.X64, true)!.Contains("standard x64 installer"), "the ARM one on a normal PC");
        Check.True(Rules.NoRoom(160_000_000, @"C:\").Contains("drive C:.") && Rules.NoRoom(160_000_000, @"C:\").Contains("321 MB"), "no room: " + Rules.NoRoom(160_000_000, @"C:\"));
        Check.True(Rules.Explain(112) != null && Rules.Explain(4551) != null && Rules.Explain(225) != null && Rules.Explain(5) == null, "known errors");
    }
}

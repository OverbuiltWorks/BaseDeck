using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BaseDeck.Presets;

/// <summary>
/// The presets: a few that come with BaseDeck, and the user's own (saved or imported from a Sonar share link),
/// one JSON file each.
/// </summary>
public sealed partial class PresetLibrary
{
    private const string SteelSeriesCdnHost = "community-configs.steelseriescdn.com";

    public static string DataDir => AppEnv.DataDir;
    public static string MineDir => Path.Combine(DataDir, "my-presets");

    /// <summary>Preset files that couldn't be read last time, for the user to know.</summary>
    public IReadOnlyList<string> Unreadable { get; private set; } = [];

    public List<EqPreset> LoadAll()
    {
        var bad = new List<string>();
        var all = LoadMine(bad);
        all.AddRange(BuiltInPresets.All);
        Unreadable = bad;
        return all;
    }

    private static List<EqPreset> LoadMine(List<string> bad)
    {
        var mine = new List<EqPreset>();
        string[] files;
        try { files = Directory.Exists(MineDir) ? Directory.GetFiles(MineDir, "*.json") : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); bad.Add(MineDir); return mine; }
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try { mine.Add(ParseMine(File.ReadAllText(file), file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            {
                App.Log($"{Path.GetFileName(file)}: {e.Message}");
                bad.Add(Path.GetFileName(file));
            }
        }
        return mine;
    }

    /// <summary>A preset file: {"name", "gains": ten numbers} or {"name", "sonar": an imported preset}.</summary>
    /// <exception cref="FormatException"/>
    internal static EqPreset ParseMine(string json, string file) => Readable(() =>
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Not a preset file.");
        string name = Text(root["name"]) ?? Path.GetFileNameWithoutExtension(file);
        if (root["gains"] is JsonArray { Count: Eq.HardwareEq.BandCount } arr)
        {
            var gains = arr.Select(x => x!.GetValue<double>()).ToArray();
            if (!gains.All(double.IsFinite)) throw new FormatException("Band levels must be valid numbers.");
            return new EqPreset { Name = name, Category = "My presets", Source = PresetSource.Mine, Gains = gains, FilePath = file };
        }
        if (root["sonar"] is not { } sonar) throw new FormatException("File must contain either 10 band levels or an imported curve.");
        return new EqPreset { Name = name, Category = "My presets", Source = PresetSource.Mine, Parametric = EqPreset.ParseSonar(sonar), FilePath = file };
    });

    /// <summary>JSON can be wrong in many ways; callers only need to know that it is.</summary>
    private static T Readable<T>(Func<T> parse)
    {
        try { return parse(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or NullReferenceException or OverflowException)
        { throw new FormatException("This file isn't a valid preset, or it's damaged.", e); }
    }

    /// <summary>A name out of a file or a link, as one line. The limit is looser than the one for new names: a number may have been added to make it different.</summary>
    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && OneLine(s, 100) is { Length: > 0 } name ? name : null;

    /// <summary>A name for a preset that is new here.</summary>
    internal static string NewName(string name) => OneLine(name, 60);

    /// <summary>Spaces stay as they are: favourites and games find a preset by its name.</summary>
    private static string OneLine(string s, int longest)
    {
        s = LineBreaks().Replace(s, " ").Trim();
        if (s.Length > longest) s = s[..(char.IsHighSurrogate(s[longest - 1]) ? longest - 1 : longest)].Trim(); // not through the middle of an emoji
        return s;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[\p{Cc}\u2028\u2029]+")] private static partial System.Text.RegularExpressions.Regex LineBreaks();

    public static EqPreset SaveMine(string name, double[] gains)
    {
        Directory.CreateDirectory(MineDir);
        var path = ResolveMinePath(name, overwriteSameName: true);
        var obj = new JsonObject { ["name"] = name, ["gains"] = new JsonArray(gains.Select(g => (JsonNode)g).ToArray()) };
        WriteAllTextAtomic(path, obj.ToJsonString(EqPreset.Json));
        return new EqPreset { Name = name, Category = "My presets", Source = PresetSource.Mine, Gains = (double[])gains.Clone(), FilePath = path };
    }

    /// <summary>Another name in the same file. Everything else in it stays, and nothing is written when it can't be read.</summary>
    /// <exception cref="FormatException"/>
    internal static EqPreset Rename(EqPreset p, string name) => Readable(() =>
    {
        var root = JsonNode.Parse(File.ReadAllText(p.FilePath!)) as JsonObject ?? throw new FormatException("Not a preset file.");
        root["name"] = name;
        string text = root.ToJsonString(EqPreset.Json);
        var renamed = ParseMine(text, p.FilePath!);
        WriteAllTextAtomic(p.FilePath!, text);
        return renamed;
    });

    public static EqPreset SaveMineParametric(string name, JsonNode sonarPreset)
    {
        Directory.CreateDirectory(MineDir);
        var skipped = new List<string>();
        var bands = EqPreset.ParseSonar(sonarPreset, skipped); // validates
        name = UniqueMineName(name);
        var path = ResolveMinePath(name, overwriteSameName: false);
        var obj = new JsonObject { ["name"] = name, ["sonar"] = sonarPreset.DeepClone() };
        WriteAllTextAtomic(path, obj.ToJsonString(EqPreset.Json));
        return new EqPreset { Name = name, Category = "My presets", Source = PresetSource.Mine, Parametric = bands, FilePath = path, SkippedFilters = skipped };
    }

    /// <summary>Save pasted text as one of the user's presets, fetching it first when it is a Sonar link.</summary>
    /// <exception cref="FormatException">With a message for the user.</exception>
    public static async Task<EqPreset> ImportAsync(PastedPreset p, string? name = null, HttpMessageHandler? handler = null, CancellationToken ct = default)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (p.Link != null) return ImportSonar(await FetchAsync(ShareLinkTarget(p.Link), handler, ct), name);
        name = NewName(name ?? p.Name ?? "Imported preset");
        if (string.IsNullOrEmpty(name)) name = "Imported preset";
        return p.Gains != null ? SaveMine(UniqueMineName(name), p.Gains) : SaveMineParametric(name, ShareText.ToSonar(p.Bands!));
    }

    /// <summary>
    /// Import a Sonar share link (https://www.steelseries.com/deeplink/gg/sonar/config/v1/import?url=…).
    /// The url parameter is base64 of a SteelSeries CDN address that serves the preset JSON.
    /// </summary>
    /// <exception cref="FormatException">With a message for the user.</exception>
    public static async Task<EqPreset> ImportShareLinkAsync(string link, HttpMessageHandler? handler = null, CancellationToken ct = default)
    {
        var address = ShareLinkTarget(link);
        string json = await FetchAsync(address, handler, ct);
        return ImportSonar(json);
    }

    internal static Uri ShareLinkTarget(string link)
    {
        const string wrong = "That isn't a Sonar share link. It should start with https://www.steelseries.com/deeplink/gg/sonar/";
        if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri)) throw new FormatException(wrong);
        var b64 = System.Web.HttpUtility.ParseQueryString(uri.Query)["url"] ?? throw new FormatException(wrong);
        // "+" arrives as a space when the link wasn't escaped.
        b64 = b64.Replace(' ', '+').Replace('-', '+').Replace('_', '/').TrimEnd('=');
        b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
        var bytes = new byte[b64.Length];
        if (!Convert.TryFromBase64String(b64, bytes, out int n)) throw new FormatException("The link is incomplete. Copy the full link and try again.");
        if (!Uri.TryCreate(System.Text.Encoding.UTF8.GetString(bytes, 0, n), UriKind.Absolute, out var target) || !IsSteelSeries(target))
            throw new FormatException("This link doesn't point to SteelSeries' preset server, so BaseDeck didn't open it.");
        return target;
    }

    private static bool IsSteelSeries(Uri u) => u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && string.IsNullOrEmpty(u.UserInfo) && u.Host.Equals(SteelSeriesCdnHost, StringComparison.OrdinalIgnoreCase);

    private static async Task<string> FetchAsync(Uri address, HttpMessageHandler? handler, CancellationToken ct = default)
    {
        using var http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BaseDeck");
        try
        {
            for (int hop = 0; hop < 3; hop++)
            {
                using var r = await http.GetAsync(address, ct);
                if ((int)r.StatusCode is >= 300 and < 400 && r.Headers.Location is { } to)
                {
                    address = new Uri(address, to);
                    if (!IsSteelSeries(address)) throw new FormatException("This link redirects away from SteelSeries' preset server, so BaseDeck didn't open it.");
                    continue;
                }
                if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Gone)
                    throw new FormatException("This preset is no longer shared, or the link is incomplete.");
                if (!r.IsSuccessStatusCode) throw new FormatException($"SteelSeries' preset server returned an error ({(int)r.StatusCode}). Try again later.");
                // JSON is UTF-8, whatever character set the server names: one that .NET doesn't know would be an error.
                using var text = new StreamReader(await r.Content.ReadAsStreamAsync(ct), System.Text.Encoding.UTF8);
                return await text.ReadToEndAsync(ct);
            }
            throw new FormatException("Too many redirects while fetching the link.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        { throw new FormatException("SteelSeries' preset server can't be reached. Check your internet connection and try again.", e); }
    }

    /// <summary>Save what a share link delivered as one of the user's presets.</summary>
    internal static EqPreset ImportSonar(string json, string? wanted = null) => Readable(() =>
    {
        var payload = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("This link didn't return a Sonar EQ preset.");
        var outer = payload["data"] as JsonObject;
        JsonNode data = outer?["data"] ?? outer ?? payload;
        string name = wanted ?? Text((payload["metadata"] as JsonObject)?["name"]) ?? Text(outer?["name"]) ?? Text(payload["name"]) ?? "Imported preset";
        string clean = NewName(name);
        return SaveMineParametric(clean.Length > 0 ? clean : "Imported preset", data);
    });

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static bool IsReservedDeviceName(string stem)
    {
        int dot = stem.IndexOf('.');
        string head = (dot >= 0 ? stem[..dot] : stem).TrimEnd();
        return ReservedDeviceNames.Contains(head);
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray())
            .Trim()
            .TrimEnd('.', ' ');
        if (s.Length > 80) s = s[..80].TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(s)) return "preset";
        if (IsReservedDeviceName(s)) s = "_" + s;
        return s;
    }

    private static string? TryReadPresetName(string path)
    {
        try { return Text((JsonNode.Parse(File.ReadAllText(path)) as JsonObject)?["name"]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    private static string ResolveMinePath(string name, bool overwriteSameName)
    {
        if (overwriteSameName && Directory.Exists(MineDir))
        {
            foreach (var f in Directory.EnumerateFiles(MineDir, "*.json"))
                if (string.Equals(TryReadPresetName(f), name, StringComparison.OrdinalIgnoreCase))
                    return f;
        }
        string stem = SafeFileName(name);
        for (int n = 1; ; n++)
        {
            string candidate = Path.Combine(MineDir, n == 1 ? $"{stem}.json" : $"{stem} ({n}).json");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    internal static string UniqueMineName(string baseName)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(MineDir))
        {
            foreach (var f in Directory.EnumerateFiles(MineDir, "*.json"))
                existing.Add(TryReadPresetName(f) ?? Path.GetFileNameWithoutExtension(f));
        }
        string name = baseName;
        for (int n = 2; existing.Contains(name); n++)
            name = $"{baseName} ({n})";
        return name;
    }

    internal static void WriteAllTextAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var f = new FileStream(tmp, FileMode.CreateNew))
            {
                f.Write(System.Text.Encoding.UTF8.GetBytes(content));
                f.Flush(flushToDisk: true); // before it replaces the old file, or a power cut can leave an empty one
            }
            for (int tries = 0; ; tries++)
            {
                try { File.Move(tmp, path, overwrite: true); return; }
                // A virus scanner, a backup or a cloud folder may be reading the old file: that takes a moment.
                catch (Exception e) when (tries < 5 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(20); }
            }
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}

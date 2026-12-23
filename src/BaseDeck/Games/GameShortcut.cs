using System.IO;
using System.Text.RegularExpressions;

namespace BaseDeck.Games;

/// <summary>Which program a shortcut on the desktop starts.</summary>
internal static partial class GameShortcut
{
    /// <param name="steam">Steam's own folder, or null.</param>
    /// <returns>The program and, if the shortcut tells, the game's name; null when it leads nowhere BaseDeck can follow.</returns>
    public static (string Path, string? Name)? Follow(string file, string? steam)
    {
        try
        {
            string says;
            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var (target, arguments) = Read(file);
                says = arguments;
                if (SteamGame().Match(says) is { Success: false })
                    return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target) ? (target, null) : null;
            }
            else says = new FileInfo(file).Length < 100_000 ? File.ReadAllText(file) : "";
            return SteamGame().Match(says) is { Success: true } m && steam != null ? OfSteam(m.Groups[1].Value, steam) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException) { App.Log(e); return null; }
    }

    [GeneratedRegex(@"(?:steam://(?:rungameid|run|launch)/|-applaunch\s+)(\d+)", RegexOptions.IgnoreCase)] private static partial Regex SteamGame();
    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase)] private static partial Regex Library();
    [GeneratedRegex(@"""installdir""\s+""([^""]+)""", RegexOptions.IgnoreCase)] private static partial Regex Folder();
    [GeneratedRegex(@"""name""\s+""([^""]+)""", RegexOptions.IgnoreCase)] private static partial Regex Name();

    /// <summary>A Steam shortcut holds only the game's number. Steam's own files say in which folder that game is.</summary>
    private static (string, string?)? OfSteam(string number, string steam)
    {
        var libraries = new List<string> { steam };
        var list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(list)) libraries.AddRange(Library().Matches(File.ReadAllText(list)).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        foreach (var library in libraries)
        {
            var manifest = Path.Combine(library, "steamapps", $"appmanifest_{number}.acf");
            if (!File.Exists(manifest)) continue;
            var text = File.ReadAllText(manifest);
            if (Folder().Match(text) is not { Success: true } f) continue;
            var folder = Path.Combine(library, "steamapps", "common", f.Groups[1].Value);
            if (!Directory.Exists(folder)) continue;
            // Which of its programs is the game can't be told from here, but every program below this one's folder counts as the game.
            var programs = Directory.GetFiles(folder, "*.exe");
            var path = programs.Length == 1 ? programs[0] : Path.Combine(folder, f.Groups[1].Value + ".exe");
            return (Path.GetFullPath(path), Name().Match(text) is { Success: true } n ? n.Groups[1].Value.Replace("™", "").Replace("®", "").Trim() : null);
        }
        return null;
    }

    private static (string Target, string Arguments) Read(string file)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            dynamic link = shell.CreateShortcut(file);
            try { return ((string)link.TargetPath, (string)link.Arguments); }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(link); }
        }
        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
    }

    public static string? SteamFolder() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string { Length: > 0 } s ? s.Replace('/', '\\') : null;
}

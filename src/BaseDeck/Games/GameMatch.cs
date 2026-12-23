using System.IO;

namespace BaseDeck.Games;

/// <summary>Which of the user's games a running program is.</summary>
internal static class GameMatch
{
    /// <summary>Folders that say nothing about whose they are: the one above has to match too.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "bin64", "binaries", "x64", "x86", "win64", "win32", "win_x64", "windows", "retail", "release", "live", "game", "content", "client", "system" };

    /// <summary>Folders that hold many games: a program somewhere below isn't a part of the one that lies there.</summary>
    private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
        { "games", "common", "steamapps", "steam", "steamlibrary", "xboxgames", "epic games", "gog games", "riot games", "ea games", "program files", "program files (x86)",
          "programs", "windows", "system32", "desktop", "downloads", "documents" };

    public static GameProfile? Find(IReadOnlyList<GameProfile> games, RunningProgram p)
    {
        GameProfile? best = null;
        double rank = 0;
        bool twice = false;
        foreach (var g in games)
        {
            double r = Rank(g, p);
            if (r <= 0 || r < rank) continue;
            if (r == rank) { twice = true; continue; }
            (best, rank, twice) = (g, r, false);
        }
        if (rank == NameOnly && twice) return null; // it could be either
        return best is { On: true } ? best : null; // one that is switched off doesn't make room for a looser match
    }

    private const double NameOnly = 10;

    private static double Rank(GameProfile g, RunningProgram p)
    {
        bool sameExe = g.Exe.Equals(p.Exe, StringComparison.OrdinalIgnoreCase);
        if (g.Package != null && p.Package != null)
            return !g.Package.Equals(p.Package, StringComparison.OrdinalIgnoreCase) ? 0 : sameExe ? 100 : 40;
        if (p.Path == null) return sameExe ? NameOnly : 0; // Windows didn't say where it is
        if (g.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase)) return 90;
        if (g.Path.Length == 0) return 0;
        if (Tail(g.Path).Equals(Tail(p.Path), StringComparison.OrdinalIgnoreCase)) return 70; // moved to another drive or library
        // A small program in the game's folder that only starts the real one, somewhere below it.
        if (Path.GetDirectoryName(g.Path) is { } folder && Path.GetFileName(folder) is { Length: > 0 } name && !Shared.Contains(name) && !Common.Contains(name)
            && p.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) && !p.Path[folder.Length..].Contains("\\steamapps\\", StringComparison.OrdinalIgnoreCase))
            return 30 + folder.Length / 100_000.0; // the innermost folder wins
        return 0;
    }

    /// <summary>The file and the folders above it, up to one that has a name of its own. "Halo\Binaries\Win64\Halo.exe"</summary>
    internal static string Tail(string path)
    {
        var parts = path.Split('\\');
        string tail = parts[^1];
        for (int i = parts.Length - 2; i > 0; i--)
        {
            bool version = IsVersion(parts[i]);
            tail = (version ? "*" : parts[i]) + "\\" + tail;
            if (!version && !Common.Contains(parts[i])) break;
        }
        return tail;
    }

    /// <summary>"1.20.4", "app-1.0.9", "version-3f2a…": another one after each update.</summary>
    private static bool IsVersion(string folder) => folder.StartsWith("version-", StringComparison.OrdinalIgnoreCase)
        || (folder.StartsWith("app-", StringComparison.OrdinalIgnoreCase) ? folder[4..] : folder) is { Length: > 2 } v && v.Contains('.') && v.All(c => char.IsAsciiDigit(c) || c == '.');

    /// <summary>Remember where the game is now, and its package. True if something changed.</summary>
    public static bool Learn(GameProfile g, RunningProgram p)
    {
        bool changed = false;
        if (g.Package == null && p.Package != null && g.Exe.Equals(p.Exe, StringComparison.OrdinalIgnoreCase)) { g.Package = p.Package; changed = true; }
        if (p.Path != null && p.Path != g.Path && (g.Exe.Equals(p.Exe, StringComparison.OrdinalIgnoreCase))) { g.Path = p.Path; changed = true; }
        return changed;
    }

    /// <summary>…\WindowsApps\Name_1.2.3.0_x64__publisher\… is of the family "Name_publisher".</summary>
    public static string? FamilyOf(string? path)
    {
        int at = path?.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return null;
        var folder = path![(at + 13)..].Split('\\')[0].Split('_');
        return folder.Length == 5 && folder[0].Length > 0 && folder[4].Length > 0 ? $"{folder[0]}_{folder[4]}" : null;
    }
}

/// <summary>What to call a program: its own description, unless that is a leftover from the tools it was made with.</summary>
internal static class GameName
{
    private static readonly HashSet<string> Empty = new(StringComparer.OrdinalIgnoreCase)
        { "BootstrapPackagedGame", "UnrealEngine", "Unreal Engine", "UE4Game", "UnrealGame", "Unity", "Unity Player", "UnityPlayer", "Application", "Game", "Electron", "Launcher", "Client",
          "Java(TM) Platform SE binary", "OpenJDK Platform binary", "OpenJDK Platform", "Win64", "TODO: <File description>", "TODO: <Product name>" };

    public static string Of(string? description, string? product, string title, string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        foreach (var end in new[] { "-Win64-Shipping", "-WinGDK-Shipping", "-Win32-Shipping" })
            if (stem.EndsWith(end, StringComparison.OrdinalIgnoreCase)) stem = stem[..^end.Length];
        title = title.Trim();
        bool goodTitle = title.Length is > 0 and <= 60;
        foreach (var s in new[] { description, product })
        {
            var name = s?.Replace("™", "").Replace("®", "").Replace("(TM)", "").Replace("(R)", "").Trim();
            if (string.IsNullOrEmpty(name) || Empty.Contains(name) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !name.Any(char.IsLetter)) continue;
            if (goodTitle && name.Equals(stem, StringComparison.OrdinalIgnoreCase)) return title; // "hl2" says less than the window does
            return name.Length > 60 ? name[..60].Trim() : name;
        }
        return goodTitle ? title : stem.Length > 0 ? stem : "Game";
    }

    /// <summary>Reads the file, so not on the UI thread for many of them.</summary>
    public static string OfFile(string path, string title = "")
    {
        try
        {
            var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            return Of(v.FileDescription, v.ProductName, title, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Of(null, null, title, path); }
    }
}

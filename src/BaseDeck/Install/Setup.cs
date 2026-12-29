using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BaseDeck.Install;

/// <summary>Per-user registry values, replaceable for the tests.</summary>
internal interface IUserRegistry
{
    object? Get(string key, string name);
    void Set(string key, string name, object value);
    void Delete(string key, string name);
    void DeleteKey(string key);
}

/// <summary>Where things go. All of it belongs to the current Windows user: no administrator rights.</summary>
internal sealed record SetupPlaces(string Programs, string StartMenu, string Data, IUserRegistry Registry)
{
    /// <summary>The app these places are for: this one, or the one it replaces.</summary>
    public string Id { get; init; } = AppEnv.Id;
    public string Title { get; init; } = AppEnv.Title;

    /// <summary>The user's desktop; empty where there is none to use.</summary>
    public string Desktop { get; init; } = "";

    public string Target => Path.Combine(Programs, Id);
    public string Exe => Path.Combine(Target, Id + ".exe");
    public string Shortcut => Path.Combine(StartMenu, Title + ".lnk");
    public string DesktopShortcut => Desktop.Length > 0 ? Path.Combine(Desktop, Title + ".lnk") : "";
    public string UninstallKey => Setup.UninstallKeys + Id;

    /// <summary>The same, but in another folder: in one of its own there, unless that is what was chosen.</summary>
    public SetupPlaces In(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        return this with { Programs = string.Equals(Path.GetFileName(folder), Id, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(folder) is { } above ? above : folder };
    }

    /// <summary>Where it was installed last, or null.</summary>
    internal static string? ProgramsOf(IUserRegistry registry, string id) =>
        registry.Get(Setup.UninstallKeys + id, "InstallLocation") is string at && Path.IsPathFullyQualified(at)
            && string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(at)), id, StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(at)) : null;

    public static SetupPlaces Real()
    {
        var registry = new CurrentUserRegistry();
        return new(ProgramsOf(registry, AppEnv.Id) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppEnv.DataDir, registry) { Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) };
    }

    /// <summary>`--demo --install` and `--demo --uninstall` go through the motions in a temporary folder, without the registry.</summary>
    public static SetupPlaces Demo() => new(Path.Combine(AppEnv.DataDir, "Programs"), Path.Combine(AppEnv.DataDir, "Start Menu"), Path.Combine(AppEnv.DataDir, "Data"), new NoRegistry()) { Desktop = Path.Combine(AppEnv.DataDir, "Desktop") };

    public static SetupPlaces Current => AppEnv.Demo ? Demo() : Real();

    private sealed class NoRegistry : IUserRegistry
    {
        public object? Get(string key, string name) => null;
        public void Set(string key, string name, object value) { }
        public void Delete(string key, string name) { }
        public void DeleteKey(string key) { }
    }

}

/// <summary>What the user can choose when installing.</summary>
internal sealed record SetupChoices(string Programs, bool StartMenu, bool Desktop, bool WithWindows, bool Launch = false)
{
    /// <summary>As it is now, so that an update changes nothing. The first time: Desktop shortcut checked; Start menu, startup, and launch unchecked.</summary>
    public static SetupChoices Now(SetupPlaces p)
    {
        bool installed = File.Exists(p.Exe) && p.Registry.Get(p.UninstallKey, "UninstallString") is string;
        // What the app under its earlier name had, this one gets too.
        if (!installed && EarlierApp.Installed(p) is { } old) return Now(old) with { Programs = p.Programs, WithWindows = p.Registry.Get(Setup.RunKey, p.Id) is string || Now(old).WithWindows, Launch = false };
        return new(p.Programs, installed && File.Exists(p.Shortcut), !installed || ShellLink.LeadsTo(p.DesktopShortcut, p.Exe), p.Registry.Get(Setup.RunKey, p.Id) is string, Launch: false);
    }
}

internal sealed class CurrentUserRegistry : IUserRegistry
{
    public object? Get(string key, string name) { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(name); }
    public void Set(string key, string name, object value) { using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key); k.SetValue(name, value); }
    public void Delete(string key, string name) { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, writable: true); k?.DeleteValue(name, false); }
    public void DeleteKey(string key) => Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false);
}

/// <summary>
/// Installs BaseDeck for the current Windows user and removes it again. It copies and removes only its own files: the
/// ones named in BaseDeck.files, which comes with the download, or just the program when that is a single file.
/// Neither the headset nor anything outside the user's own folders is touched.
/// </summary>
internal static class Setup
{
    public const string ExeName = AppEnv.Id + ".exe", ListName = AppEnv.Id + ".files";
    internal const string UninstallKeys = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\", UninstallKey = UninstallKeys + AppEnv.Id;
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private const string OldSuffix = ".update-old";

    /// <summary>The program's own files in a folder, relative to it.</summary>
    internal static List<string> OwnFiles(string folder, string id = AppEnv.Id)
    {
        string exe = id + ".exe", listName = id + ".files", list = Path.Combine(folder, listName);
        if (File.Exists(list))
        {
            string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            return File.ReadAllLines(list).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains('\0')).Append(exe).Append(listName).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(l => Path.GetFullPath(Path.Combine(folder, l)).StartsWith(root, StringComparison.OrdinalIgnoreCase)) // a damaged list must not reach elsewhere
                .ToList();
        }
        if (File.Exists(Path.Combine(folder, id + ".dll")))
            throw new InvalidOperationException($"{listName} is missing. Re-extract the full download and run setup from there.");
        return [exe];
    }

    /// <summary>
    /// A copy without the mark that says "downloaded from the internet", which File.Copy would bring along: Windows has asked
    /// about the download already, and would ask again at the first start from the Start menu.
    /// </summary>
    private static long CopyContent(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        using var copy = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        source.CopyTo(copy);
        return copy.Length;
    }

    /// <summary>Why it can't go into that folder, in words for the user; null when it can.</summary>
    /// <param name="now">Where it is, or would be by itself.</param>
    public static string? WhyNotIn(SetupPlaces to, SetupPlaces now)
    {
        if (string.Equals(to.Target, now.Target, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            if (!Path.IsPathFullyQualified(to.Programs) || to.Programs.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(to.Programs)!).DriveType != DriveType.Fixed)
                return "Choose a folder on an internal drive.";
            string target = Path.GetFullPath(to.Target) + "\\", data = Path.GetFullPath(to.Data) + "\\";
            if (target.StartsWith(data, StringComparison.OrdinalIgnoreCase) || data.StartsWith(target, StringComparison.OrdinalIgnoreCase))
                return "BaseDeck stores your settings in that folder. Choose another folder.";
            if (target.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) + "\\", StringComparison.OrdinalIgnoreCase)) return "BaseDeck is already running from that folder. Choose another folder.";
            // Updating and removing work on the whole folder, so it must not hold somebody else's files.
            if (File.Exists(to.Target) || Directory.Exists(to.Target) && !File.Exists(to.Exe) && Directory.EnumerateFileSystemEntries(to.Target).Any())
                return $"That folder already contains other files ({to.Target}). Choose an empty folder.";
            string? there = to.Target;
            while (there != null && !Directory.Exists(there)) there = Path.GetDirectoryName(there);
            var probe = Path.Combine(there!, $".{to.Id}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return null;
        }
        catch (UnauthorizedAccessException) { return "BaseDeck doesn't have permission to write to that folder without administrator rights. Choose another folder."; }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return $"That folder can't be used: {e.Message}"; }
    }

    /// <summary>After it was installed somewhere else: takes its own files out of the old folder. What isn't ours stays.</summary>
    public static void RemoveFrom(SetupPlaces old)
    {
        RemoveLeftovers(old);
        if (!Directory.Exists(old.Target)) return;
        foreach (var f in SafeOwnFiles(old.Target, old.Id).OrderBy(f => f.Equals(old.Id + ".files", StringComparison.OrdinalIgnoreCase))) // the list goes last
            Patiently(() => { if (File.Exists(Path.Combine(old.Target, f))) File.Delete(Path.Combine(old.Target, f)); });
        RemoveEmptyFolders(old.Target);
    }

    /// <summary>There when it is wanted; otherwise gone, if it was ours.</summary>
    private static void PutShortcut(string file, bool wanted, SetupPlaces to, string? before)
    {
        if (file.Length == 0) return;
        if (wanted)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            ShellLink.Create(file, to.Exe, "Control the Arctis Nova Pro Wireless");
        }
        else if (ShellLink.LeadsTo(file, to.Exe) || before != null && ShellLink.LeadsTo(file, before)) ShellLink.Delete(file);
    }

    /// <param name="choices">Null: everything stays as it is.</param>
    /// <param name="before">The installed program it replaces, when that is in another folder.</param>
    /// <returns>Shortcuts that were wanted but couldn't be made, in words for the user. The program works without them.</returns>
    public static IReadOnlyList<string> Install(string source, SetupPlaces to, string version, SetupChoices? choices = null, string? before = null)
    {
        choices ??= SetupChoices.Now(to);
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (string.Equals(source, Path.GetFullPath(to.Target), StringComparison.OrdinalIgnoreCase)) return [];
        var files = OwnFiles(source, to.Id);
        var missing = files.Where(f => !File.Exists(Path.Combine(source, f))).ToList();
        if (missing.Count > 0) throw new FileNotFoundException($"The download is incomplete: {missing[0]} is missing. Extract it again.");

        RemoveLeftovers(to);
        // Copy everything first; the installed version is only replaced when that has worked.
        string fresh = to.Target + ".update-new", old = to.Target + OldSuffix;
        RemoveFolder(fresh); // only ever holds copies
        if (Directory.Exists(old))
        {
            // An update was interrupted.
            if (Directory.Exists(to.Target)) BringBack(old, to); else Directory.Move(old, to.Target);
        }
        long bytes = 0;
        try
        {
            foreach (var f in files)
            {
                var copy = Path.Combine(fresh, f);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                bytes += CopyContent(Path.Combine(source, f), copy);
                File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(Path.Combine(source, f)));
            }
            if (Directory.Exists(to.Target)) Patiently(() => Directory.Move(to.Target, old));
            try { Patiently(() => Directory.Move(fresh, to.Target)); }
            catch { if (Directory.Exists(old)) Patiently(() => Directory.Move(old, to.Target)); throw; }
        }
        catch { RemoveFolder(fresh); throw; }

        // The new version is in place. If this fails, the next installation finishes it.
        try { if (Directory.Exists(old)) BringBack(old, to); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }

        var r = to.Registry;
        r.Set(to.UninstallKey, "DisplayName", to.Title);
        r.Set(to.UninstallKey, "DisplayVersion", version);
        r.Set(to.UninstallKey, "Publisher", AppEnv.Maker);
        r.Set(to.UninstallKey, "URLInfoAbout", AppEnv.MakerPage);
        r.Set(to.UninstallKey, "HelpLink", AppEnv.MakerPage);
        r.Set(to.UninstallKey, "DisplayIcon", to.Exe);
        r.Set(to.UninstallKey, "InstallLocation", to.Target);
        r.Set(to.UninstallKey, "UninstallString", $"\"{to.Exe}\" --uninstall");
        r.Set(to.UninstallKey, "QuietUninstallString", $"\"{to.Exe}\" --uninstall --quiet");
        r.Set(to.UninstallKey, "EstimatedSize", (int)(bytes / 1024));
        r.Set(to.UninstallKey, "NoModify", 1);
        r.Set(to.UninstallKey, "NoRepair", 1);
        // Someone who had it start at sign-in from another folder means this one from now on.
        if (choices.WithWindows) r.Set(RunKey, to.Id, $"\"{to.Exe}\" --minimized");
        else r.Delete(RunKey, to.Id);

        // Last, because they can be refused: Windows' protection against ransomware covers the desktop, and a synced one can be away.
        var refused = new List<string>();
        foreach (var (file, wanted, name) in new[] { (to.DesktopShortcut, choices.Desktop, "Desktop"), (to.Shortcut, choices.StartMenu, "Start menu") })
        {
            try { PutShortcut(file, wanted, to, before); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException)
            {
                App.Log(e);
                if (wanted) refused.Add(name);
            }
        }
        return refused;
    }

    /// <summary>
    /// Removes the program. Its files are moved to <paramref name="trash"/>, because a running program can be moved but not
    /// deleted; the caller deletes that folder afterwards. Returns what was left behind in the program folder.
    /// </summary>
    public static List<string> Uninstall(SetupPlaces from, string trash, bool deleteData)
    {
        RemoveLeftovers(from);
        var moved = new List<(string From, string To)>();
        string? dataTrash = null;
        try
        {
            if (Directory.Exists(from.Target + OldSuffix)) BringBack(from.Target + OldSuffix, from); // of an update that wasn't finished
            foreach (var f in Directory.Exists(from.Target) ? SafeOwnFiles(from.Target, from.Id) : [])
            {
                string path = Path.Combine(from.Target, f), to = Path.Combine(trash, f);
                if (!File.Exists(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Patiently(() => File.Move(path, to));
                moved.Add((path, to));
            }
            if (deleteData && Directory.Exists(from.Data))
            {
                string staged = Path.TrimEndingDirectorySeparator(from.Data) + $".removed-{Guid.NewGuid():N}";
                Patiently(() => Directory.Move(from.Data, staged));
                dataTrash = staged;
            }
        }
        catch
        {
            if (dataTrash != null && Directory.Exists(dataTrash) && !Directory.Exists(from.Data))
                try { Directory.Move(dataTrash, from.Data); } catch { }
            foreach (var (path, to) in moved) File.Move(to, path);
            if (Directory.Exists(trash)) RemoveEmptyFolders(trash);
            throw;
        }
        if (dataTrash != null)
        {
            try { RemoveFolder(dataTrash); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
        }

        var r = from.Registry;
        if (r.Get(RunKey, from.Id) is string run && run.Contains(from.Exe, StringComparison.OrdinalIgnoreCase))
        {
            r.Delete(RunKey, from.Id);
            r.Delete(ApprovedKey, from.Id);
        }
        r.DeleteKey(from.UninstallKey);
        // An entry that can't be deleted now does nothing without the program.
        try { ShellLink.Delete(from.Shortcut); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
        try { PutShortcut(from.DesktopShortcut, wanted: false, from, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
        if (!Directory.Exists(from.Target)) return [];
        try { RemoveEmptyFolders(from.Target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // open in some window: an empty folder stays
        return Directory.Exists(from.Target) ? Contents(from.Target).ToList() : [];
    }

    /// <summary>Where the program's files go when it is removed: a new folder beside it.</summary>
    internal static string TrashFor(SetupPlaces from) => from.Target + $".removed-{Guid.NewGuid():N}";

    /// <summary>Such folders of earlier times, which couldn't be deleted then because something still used them.</summary>
    private static void RemoveLeftovers(SetupPlaces places)
    {
        try
        {
            if (!Directory.Exists(places.Programs)) return;
            foreach (var old in Directory.GetDirectories(places.Programs, places.Id + ".removed-*"))
            {
                try { Directory.Delete(old, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still in use: the next time
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
    }

    /// <summary>Files, and links to other folders as they are: what is behind a link isn't ours.</summary>
    private static IEnumerable<string> Contents(string folder)
    {
        foreach (var e in Directory.GetFileSystemEntries(folder))
        {
            if (Directory.Exists(e) && !IsLink(e)) foreach (var inner in Contents(e)) yield return inner;
            else yield return e;
        }
    }

    private static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Move what the user had put into the old program folder to the new one, then delete the old one.</summary>
    private static void BringBack(string old, SetupPlaces to)
    {
        string target = to.Target;
        var own = SafeOwnFiles(old, to.Id);
        foreach (var path in Contents(old).ToList())
        {
            var f = Path.GetRelativePath(old, path);
            if (own.Contains(f)) continue;
            var back = Path.Combine(target, f);
            while (Path.Exists(back)) back += ".kept";
            Directory.CreateDirectory(Path.GetDirectoryName(back)!);
            if (Directory.Exists(path)) Directory.Move(path, back); else File.Move(path, back);
        }
        // The list goes last: if this is interrupted, the rest must still be known as the program's own.
        foreach (var f in own.Where(f => !f.Equals(to.Id + ".files", StringComparison.OrdinalIgnoreCase)))
            Patiently(() => { if (File.Exists(Path.Combine(old, f))) File.Delete(Path.Combine(old, f)); });
        RemoveFolder(old);
    }

    private static HashSet<string> SafeOwnFiles(string folder, string id)
    {
        try { return OwnFiles(folder, id).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch (InvalidOperationException) { return new([id + ".exe"], StringComparer.OrdinalIgnoreCase); }
    }

    private static void RemoveEmptyFolders(string folder)
    {
        foreach (var d in Directory.GetDirectories(folder)) if (!IsLink(d)) RemoveEmptyFolders(d);
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private static void RemoveFolder(string folder) => Patiently(() => { if (Directory.Exists(folder)) Directory.Delete(folder, true); });

    /// <summary>A program that has just closed, or a virus scanner, can hold a file for a moment longer: try for about three seconds.</summary>
    private static void Patiently(Action action)
    {
        for (int tries = 0; ; tries++)
        {
            try { action(); return; }
            catch (Exception e) when (tries < 20 && (e is IOException or UnauthorizedAccessException)) { Thread.Sleep(150); }
        }
    }
}

/// <summary>Creates Start menu shortcuts.</summary>
internal static class ShellLink
{
    public static void Create(string file, string target, string description)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetDescription(description);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(file, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
        Tell(SHCNE_CREATE, file);
    }

    public static void Delete(string file)
    {
        if (!File.Exists(file)) return;
        File.Delete(file);
        Tell(SHCNE_DELETE, file);
    }

    /// <summary>The Start menu can go on showing a shortcut that is gone, until Windows looks again by itself.</summary>
    private static void Tell(int what, string file)
    {
        SHChangeNotify(what, SHCNF_PATHW, file, IntPtr.Zero);
        SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSH, Path.GetDirectoryName(file)!, IntPtr.Zero);
    }

    private const int SHCNE_CREATE = 0x2, SHCNE_DELETE = 0x4, SHCNE_UPDATEDIR = 0x1000;
    private const uint SHCNF_PATHW = 0x5, SHCNF_FLUSH = 0x1000;
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern void SHChangeNotify(int what, uint flags, string item, IntPtr none);

    /// <summary>Is this a shortcut to that program?</summary>
    public static bool LeadsTo(string file, string program)
    {
        if (file.Length == 0 || !File.Exists(file)) return false;
        try { return string.Equals(TargetOf(file), program, StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { return false; } // not a shortcut, whatever its name
    }

    public static string TargetOf(string file)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(file, 0);
            var path = new StringBuilder(1024);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            return path.ToString();
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class CShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}

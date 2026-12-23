using System.IO;
using System.Runtime.InteropServices;

namespace BaseDeck.Install;

/// <summary>
/// Is this the Microsoft Store version? Windows installs, updates and removes that one itself, keeps its files in a private
/// folder that goes with it, and hides what it writes to the registry from the rest of Windows.
/// </summary>
internal static class StorePackage
{
    private delegate int Ask(ref uint length, char[]? text);

    private static readonly Lazy<string?> Family = new(() => IsOurs(Tell(GetCurrentPackagePath), AppContext.BaseDirectory) ? Tell(GetCurrentPackageFamilyName) : null);

    /// <summary>
    /// A program that a Store app starts counts as part of that app's package: this one too, when it is removed in Windows'
    /// Settings or opened from a browser out of the Store. It is the Store version only if it lies in the package's folder.
    /// </summary>
    internal static bool IsOurs(string? package, string program) =>
        !string.IsNullOrEmpty(package) && (Path.TrimEndingDirectorySeparator(program) + "\\").StartsWith(Path.TrimEndingDirectorySeparator(package) + "\\", StringComparison.OrdinalIgnoreCase);

    private static string? Tell(Ask ask)
    {
        // "This process has no package" is an error code of its own.
        uint length = 0;
        if (ask(ref length, null) != ERROR_INSUFFICIENT_BUFFER) return null;
        var text = new char[length];
        return ask(ref length, text) == 0 ? new string(text, 0, (int)length - 1) : null;
    }

    public static bool Running => Family.Value != null;

    /// <summary>Where the user finds the app's files: Windows shows a packaged app its private folder under the usual name.</summary>
    public static string VisibleDataDir => VisiblePath(AppEnv.DataDir, Family.Value, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static string VisiblePath(string dataDir, string? family, string localAppData)
    {
        if (family == null || !dataDir.StartsWith(localAppData + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return dataDir;
        return Path.Combine(localAppData, "Packages", family, "LocalCache", "Local", Path.GetRelativePath(localAppData, dataDir));
    }

    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackageFamilyName(ref uint length, [Out] char[]? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackagePath(ref uint length, [Out] char[]? path);
}

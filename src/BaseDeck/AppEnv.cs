using System.IO;

namespace BaseDeck;

/// <summary>
/// Where this copy of the app keeps its files and which shared names it uses. The demo
/// (`--demo`, a simulated headset) and the tests use their own, so they never touch the
/// real base station, Windows' audio devices, the real settings or the public volume pipe.
/// </summary>
internal static class AppEnv
{
    /// <summary>The app's name for folders, registry entries and files, and the one people see.</summary>
    public const string Id = "BaseDeck", Title = "BaseDeck";

    public const string Maker = "Overbuilt Works", MakerPage = "https://overbuiltworks.com";

    /// <summary>Simulated headset and audio device; nothing real is opened.</summary>
    public static bool Demo { get; set; }

    /// <summary>The tests open their own windows: starting up must not.</summary>
    public static bool Testing { get; set; }

    public static string DataDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BaseDeck");

    public static string PipeName { get; set; } = "NovaLite.Volume";

    public static string InstanceName => Demo ? DemoIn(DataDir) : "BaseDeck.SingleInstance";

    /// <summary>The name of the demo that "Open the demo" starts.</summary>
    public static string DemoInstance => DemoIn(DemoDir);

    /// <summary>A demo in a temporary folder of its own (tools/Test-Release.ps1) is a separate one.</summary>
    private static string DemoIn(string folder) => "BaseDeck.Demo." + folder.Replace('\\', '/');
    private static string DemoDir => Path.Combine(Path.GetTempPath(), "BaseDeck-demo");

    /// <summary>Started by Windows at sign-in: no window. In a Store package Windows doesn't pass options, but can be asked.</summary>
    public static bool StartMinimized { get; set; } = Environment.GetCommandLineArgs().Contains("--minimized");

    public static void UseDemo()
    {
        Demo = true;
        DataDir = DemoDir;
        PipeName = "NovaLite.Volume.Demo";
    }
}

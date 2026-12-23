using System.Diagnostics;

namespace BaseDeck.Device;

/// <summary>Is SteelSeries GG running? Both apps can drive the base station at once and undo each other's changes.</summary>
internal static class GgWatch
{
    internal static readonly string[] ProcessNames =
        { "SteelSeriesGG", "SteelSeriesGGClient", "SteelSeriesEngine", "SteelSeriesEngine3", "SteelSeriesSonar" };

    public static bool IsRunning()
    {
        foreach (var name in ProcessNames)
        {
            var found = Process.GetProcessesByName(name);
            foreach (var p in found) p.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }
}

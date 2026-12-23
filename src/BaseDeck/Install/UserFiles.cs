using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BaseDeck.Install;

/// <summary>The user's own files in the data folder: settings, presets and the backup of the headset. Everything else there can be made again.</summary>
internal static class UserFiles
{
    private const string SettingsFile = "settings.json", PresetFolder = "my-presets";

    /// <summary>Relative names; the settings come last, because having them means that everything is there.</summary>
    /// <param name="notes">Also the app's notes to its next start about what it still has to put back (.json, or no extension at all).
    /// They belong to a move to a new name, but not into a copy that may be used weeks later.</param>
    internal static List<string> In(string folder, bool notes = false)
    {
        string presets = Path.Combine(folder, PresetFolder);
        var files = Directory.Exists(presets) ? Directory.GetFiles(presets, "*.json").ToList() : [];
        if (Directory.Exists(folder)) files.AddRange(notes ? Directory.GetFiles(folder).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".json" or "")
            : Directory.GetFiles(folder, SettingsFile).Concat(Directory.GetFiles(folder, "headset-before-*.json")));
        return files.Select(f => Path.GetRelativePath(folder, f)).OrderBy(f => f.Equals(SettingsFile, StringComparison.OrdinalIgnoreCase)).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Did this app, under whatever name, make this folder? Another program can have one with the same name.</summary>
    public static bool AreOurs(string folder)
    {
        static JsonObject? Read(string file)
        {
            try { return JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
        try
        {
            if (!Directory.Exists(folder)) return false;
            if (Read(Path.Combine(folder, SettingsFile)) is { } s) return s["VolumeBridge"] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False;
            return Directory.GetFiles(folder, "headset-before-????.json").Any(f => Read(f)?["Taken"] != null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return false; }
    }

    /// <summary>Copies them. What is already in the other folder stays as it is, and nothing is removed anywhere.</summary>
    /// <param name="change">Applied to the settings' text on the way.</param>
    /// <param name="notes">See <see cref="In"/>.</param>
    /// <returns>How many files were copied.</returns>
    public static int Copy(string from, string to, Func<string, string>? change = null, bool notes = false)
    {
        int copied = 0;
        foreach (var f in In(from, notes))
        {
            var target = Path.Combine(to, f);
            if (File.Exists(target)) continue;
            var text = File.ReadAllText(Path.Combine(from, f));
            Presets.PresetLibrary.WriteAllTextAtomic(target, change == null || f != SettingsFile ? text : change(text));
            copied++;
        }
        return copied;
    }

    // ---- A copy in Documents, for the Store version, whose own files are deleted with it --------

    private static string CopyName => AppEnv.Title + " backup ";

    /// <returns>The new folder, or null when there is nothing to save yet.</returns>
    public static string? SaveCopy(string data, string documents, DateTime now)
    {
        if (In(data).Count == 0) return null;
        string name = Path.Combine(documents, CopyName + now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), folder = name;
        for (int n = 2; Path.Exists(folder); n++) folder = $"{name} ({n})";
        Copy(data, folder);
        return folder;
    }

    /// <summary>The newest copy, or null.</summary>
    public static string? FindCopy(string documents)
    {
        try
        {
            return !Directory.Exists(documents) ? null : new DirectoryInfo(documents).GetDirectories(CopyName + "????-??-??*")
                .Where(d => AreOurs(d.FullName)).OrderByDescending(d => d.CreationTimeUtc).FirstOrDefault()?.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return null; }
    }
}

using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BaseDeck.Install;

// If the app gets another name, only the namespace changes in this file.

/// <summary>
/// The app under the name it had before it was published. A renamed app takes over that one's settings, presets and headset
/// backup, and takes its place when it is installed: two of them would fight over the headset. While the names are the same,
/// all this does nothing.
/// </summary>
internal static class EarlierApp
{
    public const string Id = "NovaLite", Title = "Nova Lite";

    public static bool IsRenamed => AppEnv.Id != Id;

    /// <summary>The name that tells whether it is running; null when there is nothing to look for.</summary>
    public static string? InstanceName => IsRenamed && !AppEnv.Demo ? Id + ".SingleInstance" : null;

    /// <summary>Its settings were taken over at this start.</summary>
    public static bool TakenOver { get; private set; }

    // ---- Settings, presets and backup ------------------------------------------------------------

    /// <summary>At the first start only. The old files stay where they are.</summary>
    public static void TakeOverAtFirstStart()
    {
        if (IsRenamed && !AppEnv.Demo) TakenOver = TakeOver(DataBeside(AppEnv.DataDir), AppEnv.DataDir);
    }

    private static string DataBeside(string data) => Path.Combine(Path.GetDirectoryName(data)!, Id);

    /// <returns>True if something was taken over.</returns>
    internal static bool TakeOver(string from, string to, string title = AppEnv.Title)
    {
        if (File.Exists(Path.Combine(to, "settings.json")) || !UserFiles.AreOurs(from)) return false;
        try { return UserFiles.Copy(from, to, settings => Renamed(settings, title), notes: true) > 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return false; } // without settings.json, the next start tries again
    }

    /// <summary>Presets that come with the app are remembered as "app name|preset name", for example as favourites.</summary>
    internal static string Renamed(string settings, string title)
    {
        string old = Title + "|";
        JsonNode? Walk(JsonNode? n) => n switch
        {
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(New(p.Key), Walk(p.Value)))),
            JsonArray a => new JsonArray(a.Select(Walk).ToArray()),
            JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(New(s)),
            _ => n?.DeepClone(),
        };
        string New(string s) => s.StartsWith(old, StringComparison.Ordinal) ? title + "|" + s[old.Length..] : s;
        try { return Walk(JsonNode.Parse(settings))!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }); }
        catch (Exception e) when (e is JsonException or ArgumentException) { App.Log(e); return settings; }
    }

    // ---- The installed program -------------------------------------------------------------------

    private static SetupPlaces Places(SetupPlaces now) => now with { Id = Id, Title = Title, Programs = SetupPlaces.ProgramsOf(now.Registry, Id) ?? now.Programs };

    /// <summary>Where the earlier app is installed; null when it isn't, or when this app still has that name.</summary>
    internal static SetupPlaces? Installed(SetupPlaces now) => now.Id != Id && Places(now) is var old
        && now.Registry.Get(old.UninstallKey, "UninstallString") is string u && u.StartsWith($"\"{old.Exe}\"", StringComparison.OrdinalIgnoreCase) ? old : null;

    /// <summary>
    /// After the renamed app was installed: removes the earlier one from the Start menu, from the list of installed apps and
    /// from the start at sign-in, which the new one takes over if it was on. Another program of the same name is left alone.
    /// </summary>
    /// <param name="asked">The user has just chosen whether the new one starts with Windows: leave that as it is.</param>
    /// <returns>The folder that couldn't be emptied, because it holds files that aren't ours; or null.</returns>
    internal static string? Replace(SetupPlaces now, bool asked = false)
    {
        if (now.Id == Id) return null;
        var r = now.Registry;
        var old = Places(now);
        bool installed = Installed(now) != null;

        // It can also have been started at sign-in from the folder it was unpacked to.
        if (r.Get(Setup.RunKey, Id) is string run && IsOwnCommand(run)
            && (run.Contains($"\"{old.Exe}\"", StringComparison.OrdinalIgnoreCase) ? installed : UserFiles.AreOurs(DataBeside(now.Data))))
        {
            if (!asked)
            {
                if (r.Get(Setup.RunKey, now.Id) == null) r.Set(Setup.RunKey, now.Id, $"\"{now.Exe}\" --minimized");
                if (r.Get(Setup.ApprovedKey, now.Id) == null && r.Get(Setup.ApprovedKey, Id) is { } approved) r.Set(Setup.ApprovedKey, now.Id, approved); // still off, if it was turned off in Task Manager
            }
            r.Delete(Setup.RunKey, Id);
            r.Delete(Setup.ApprovedKey, Id);
        }
        if (!installed) return null;

        string trash = Setup.TrashFor(old);
        var left = Setup.Uninstall(old, trash, deleteData: false);
        try { if (Directory.Exists(trash)) Directory.Delete(trash, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SetupCommands.DeleteAfterExit(trash); }
        return left.Count > 0 ? old.Target : null;
    }

    /// <summary>Is this what the earlier app wrote to start itself at sign-in? Another program can have an entry of the same name.</summary>
    internal static bool IsOwnCommand(string run) =>
        run.EndsWith("\" --minimized", StringComparison.Ordinal) && string.Equals(Path.GetFileName(run.Split('"', StringSplitOptions.RemoveEmptyEntries)[0]), Id + ".exe", StringComparison.OrdinalIgnoreCase);
}

using System.IO;
using System.Text.Json;

namespace BaseDeck.Audio;

/// <summary>A program whose volume BaseDeck has changed.</summary>
internal sealed class MixEntry
{
    public string Endpoint { get; set; } = "";
    public string Session { get; set; } = "";
    public string Instance { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>Before BaseDeck first changed it.</summary>
    public float Original { get; set; }
    /// <summary>The user's own level: what it goes back to when the mix ends.</summary>
    public float Base { get; set; }
    /// <summary>What BaseDeck last set.</summary>
    public float Set { get; set; }
    /// <summary>BaseDeck ended while levels were changing, so Set may not be the last one.</summary>
    public bool Uncertain { get; set; }
}

/// <summary>
/// The levels to go back to, on disk before anything is turned down. Windows remembers every program's volume, so without
/// this a crash or a power cut would leave programs quiet for good.
/// </summary>
internal sealed class MixJournal(string file)
{
    private sealed class Content
    {
        /// <summary>Levels were changing when this was written: Set may be out of date.</summary>
        public bool Moving { get; set; }
        public List<MixEntry>? Entries { get; set; }
    }

    private const int Most = 300;
    private bool _unread;
    /// <summary>There may be levels in it, but another program had it open. Until it is read nothing is written, and so nothing turned down.</summary>
    public bool Unread => _unread;

    public static string FileIn(string folder) => Path.Combine(folder, "mix.json");

    /// <summary>Why the levels can't be written down, or null.</summary>
    public string? Problem { get; private set; }

    public (List<MixEntry> Entries, bool Moving) Read()
    {
        for (int tries = 0; ; tries++)
        {
            try
            {
                _unread = false;
                var c = JsonSerializer.Deserialize<Content>(File.ReadAllText(file));
                static bool Level(float f) => f is >= 0 and <= 1;
                var good = (c?.Entries ?? []).Where(e => e is { Endpoint.Length: > 0, Session.Length: > 0, Instance: not null, Path: not null } && Level(e.Original) && Level(e.Base) && Level(e.Set)).ToList();
                return (good, c?.Moving == true);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return ([], false); }
            catch (JsonException e)
            {
                App.Log(e);
                try { File.Move(file, file + ".unreadable", overwrite: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
                return ([], false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries < 5) { Thread.Sleep(100); continue; } // a virus scanner, usually
                App.Log(e);
                _unread = true; // it may hold somebody's levels: never replace it
                Problem = e.Message;
                return ([], false);
            }
        }
    }

    public bool Write(List<MixEntry> entries, bool moving)
    {
        if (_unread) return false;
        try
        {
            if (entries.Count > Most) entries.RemoveRange(0, entries.Count - Most);
            if (entries.Count == 0) File.Delete(file);
            else Presets.PresetLibrary.WriteAllTextAtomic(file, JsonSerializer.Serialize(new Content { Moving = moving, Entries = entries }));
            Problem = null;
            return true;
        }
        catch (DirectoryNotFoundException) { return true; } // nothing to delete
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            Problem = e.Message;
            return false;
        }
    }
}

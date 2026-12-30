using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BaseDeck.Eq;

namespace BaseDeck.Device.Models;

/// <summary>
/// The settings of a headset other than the Nova Pro Wireless as BaseDeck found them, kept before the first experimental write so
/// that they can be put back. Like <see cref="HeadsetBackup"/>: one file for each product id, never overwritten, and what couldn't be
/// read the first time is filled in later, unless BaseDeck has changed it by then.
/// </summary>
internal sealed class ModelBackup
{
    /// <summary>What stands for the EQ in <see cref="Written"/>.</summary>
    public const string EqKey = "EQ";

    public DateTime Taken { get; set; }
    public string? Headset { get; set; }
    public string? Firmware { get; set; }
    /// <summary>Settings by the opcode they belong to, as two hex digits.</summary>
    public Dictionary<string, int> Values { get; set; } = new();
    public List<ParametricBand>? Eq { get; set; }
    public string? EqName { get; set; }
    /// <summary>What BaseDeck has written: from then on the headset no longer tells the old value.</summary>
    public List<string> Written { get; set; } = new();

    /// <summary>Why this isn't in a file yet, or null.</summary>
    [JsonIgnore] public string? Unwritten { get; private set; }
    private ushort _id;

    public static string Key(byte opcode) => $"{opcode:X2}";
    private static string FilePath(ushort id) => Path.Combine(AppEnv.DataDir, $"headset-before-{id:X4}.json");

    /// <summary>There is something in it that could be put back.</summary>
    [JsonIgnore] public bool Empty => Values.Count == 0 && Eq == null;

    /// <returns>False if there may be a backup that can't be read just now: it must not be replaced.</returns>
    private static bool TryLoad(ushort id, out ModelBackup? backup)
    {
        backup = null;
        string path = FilePath(id);
        try
        {
            backup = JsonSerializer.Deserialize<ModelBackup>(File.ReadAllText(path));
            if (backup == null) return true;
            backup._id = id;
            backup.Values ??= new();
            backup.Written ??= new();
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (JsonException e)
        {
            App.Log(e);
            try { File.Move(path, $"{path}.unreadable", overwrite: true); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return false; }
    }

    private bool Save()
    {
        try
        {
            Presets.PresetLibrary.WriteAllTextAtomic(FilePath(_id), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            Unwritten = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); Unwritten = e.Message; }
        return Unwritten == null;
    }

    /// <summary>Remember what <paramref name="r"/> holds, unless an earlier backup already does. Null if there is an earlier one that can't be read just now.</summary>
    /// <param name="earlier">The one from the last call. If its file couldn't be written, it still knows the first values; the headset may not.</param>
    public static ModelBackup? Keep(HeadsetModel model, HeadsetReading r, ModelBackup? earlier = null)
    {
        if (!TryLoad(model.Id, out var b)) return null;
        bool write = b == null;
        if (b == null && earlier?._id == model.Id) b = earlier;
        b ??= new ModelBackup { Taken = DateTime.Now, Headset = model.Name, _id = model.Id };
        if (b.Firmware == null && r.Firmware != null) { b.Firmware = r.Firmware; write = true; }
        foreach (var (opcode, value) in r.Values)
            if (!b.Written.Contains(Key(opcode)) && b.Values.TryAdd(Key(opcode), value)) write = true;
        if (b.Eq == null && !b.Written.Contains(EqKey) && r.OwnEq is { } eq) { (b.Eq, b.EqName) = ([.. eq], r.EqName); write = true; }
        if (write || b.Unwritten != null) b.Save();
        return b;
    }

    /// <summary>Call before writing something. False if that couldn't be noted: then it must not be written either.</summary>
    public bool BeforeWrite(string key)
    {
        if (Written.Contains(key)) return Unwritten == null || Save();
        Written.Add(key);
        if (Save()) return true;
        Written.Remove(key);
        return false;
    }
}

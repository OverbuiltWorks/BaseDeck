using System.IO;

namespace BaseDeck;

/// <summary>
/// error.log in the data folder. Never grows without limit: it starts over at 256 KB (keeping one older file),
/// and a problem that repeats is written once a minute with a count.
/// </summary>
internal static class ErrorLog
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Lock = new();
    private static string? _last;
    private static DateTime _lastAt;
    private static int _repeats;

    public static string FilePath => Path.Combine(AppEnv.DataDir, "error.log");

    public static void Write(string text)
    {
        lock (Lock)
        {
            var now = DateTime.Now;
            if (text == _last && now - _lastAt < TimeSpan.FromMinutes(1)) { _repeats++; return; }
            string repeated = _repeats > 0 ? $"(the previous entry repeated {_repeats} times)\n" : "";
            _last = text; _lastAt = now; _repeats = 0;
            try
            {
                Directory.CreateDirectory(AppEnv.DataDir);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes) file.MoveTo(FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{repeated}[{now:s}] {text}\n\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* nowhere left to report it */ }
        }
    }
}

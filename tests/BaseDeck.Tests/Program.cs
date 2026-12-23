using System.IO;
using System.Reflection;

namespace BaseDeck.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class TestAttribute : Attribute;

internal static class Program
{
    /// <summary>`BaseDeck.Tests [filter]` runs the tests; `BaseDeck.Tests shots folder [filter]` draws the windows to PNG files; for `chance` see <see cref="Chance"/>.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        // Never the real thing: own data folder, own pipe, simulated devices.
        AppEnv.UseDemo();
        AppEnv.Testing = true;
        AppEnv.DataDir = Directory.CreateTempSubdirectory("BaseDeck-tests-").FullName;
        AppEnv.PipeName = $"BaseDeck.Tests.{Environment.ProcessId}";
        try
        {
            if (args is ["chance", _, _, ..]) return Chance.Run(args);
            return args is ["shots", var folder, ..] ? Shots.Run(folder, args.ElementAtOrDefault(2)) : RunTests(args.FirstOrDefault() ?? "");
        }
        finally { try { Directory.Delete(AppEnv.DataDir, true); } catch (IOException) { } }
    }

    /// <summary>Filter: part of a name, optionally ":2/3" for the second third of those tests.</summary>
    private static int RunTests(string filter)
    {
        int part = 0, parts = 1;
        if (filter.Split(':') is [var name0, var share])
        {
            filter = name0;
            part = int.Parse(share.Split('/')[0]) - 1; parts = int.Parse(share.Split('/')[1]);
        }
        int passed = 0;
        var failed = new List<string>();
        var tests = typeof(Program).Assembly.GetTypes().OrderBy(t => t.Name)
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
            .Where(m => $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Where((_, i) => i % parts == part);
        foreach (var test in tests)
        {
            string name = $"{test.DeclaringType!.Name}.{test.Name}";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (test.Invoke(null, null) is Task t && !t.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException("took over 60 s");
                passed++;
                Console.WriteLine($"ok    {name} ({clock.ElapsedMilliseconds} ms)");
            }
            catch (Exception e)
            {
                var cause = e is TargetInvocationException or AggregateException ? e.GetBaseException() : e;
                failed.Add(name);
                Console.WriteLine($"FAIL  {name}: {cause.Message}\n{cause.StackTrace}");
            }
        }
        Console.WriteLine($"\n{passed} passed, {failed.Count} failed{(failed.Count > 0 ? ": " + string.Join(", ", failed) : "")}");
        return failed.Count == 0 && passed > 0 ? 0 : 1;
    }
}

internal static class Check
{
    public static void True(bool condition, string what) { if (!condition) throw new Exception("expected: " + what); }
    public static void Equal<T>(T expected, T actual, string what = "value")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}");
    }
    public static void Near(double expected, double actual, double tolerance, string what = "value")
    {
        if (!(Math.Abs(expected - actual) <= tolerance)) throw new Exception($"{what}: expected {expected} ± {tolerance}, got {actual}");
    }
    public static async Task ThrowsAsync<T>(Func<Task> action, string what) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception($"{what}: expected {typeof(T).Name}");
    }

    public static void Throws<T>(Action action, string what) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception($"expected {typeof(T).Name}: {what}");
    }
    /// <summary>Wait for something that happens on another thread.</summary>
    public static async Task Eventually(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < timeoutMs; await Task.Delay(10))
            if (condition()) return;
        throw new Exception("never happened: " + what);
    }
}

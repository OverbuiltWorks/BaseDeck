using System.IO;

namespace BaseDeck.Install;

/// <summary>Whether Windows starts the app at sign-in, and turning that on and off.</summary>
internal interface IStartAtSignIn
{
    /// <summary>On or off, and what the user should know about it, if anything.</summary>
    Task<(bool On, string? Note)> ReadAsync();
    Task SetAsync(bool on);
}

/// <summary>The demo has nothing to start.</summary>
internal sealed class NoStartAtSignIn : IStartAtSignIn
{
    public Task<(bool On, string? Note)> ReadAsync() => Task.FromResult<(bool, string?)>((false, null));
    public Task SetAsync(bool on) => Task.CompletedTask;
}

/// <summary>The standard per-user Run key, so it's visible in Task Manager under Startup apps.</summary>
internal sealed class RunKeyStart(IUserRegistry registry, string? exe) : IStartAtSignIn
{
    public Task<(bool On, string? Note)> ReadAsync()
    {
        var command = registry.Get(Setup.RunKey, AppEnv.Id) as string;
        var note = ProblemOf(command, registry.Get(Setup.ApprovedKey, AppEnv.Id) as byte[], exe);
        if (note == null && EarlierStarts)
            note = command == null ? $"{EarlierApp.Title} (the earlier version) is set to start at sign-in. Check this to start {AppEnv.Title} instead."
                : $"{EarlierApp.Title} (the earlier version) also starts at sign-in. Click Retry to switch startup to {AppEnv.Title}.";
        return Task.FromResult((command != null, note));
    }

    public Task SetAsync(bool on)
    {
        if (on)
        {
            registry.Set(Setup.RunKey, AppEnv.Id, $"\"{exe}\" --minimized");
            if (EarlierStarts) registry.Delete(Setup.RunKey, EarlierApp.Id); // two would fight over the headset
        }
        else registry.Delete(Setup.RunKey, AppEnv.Id);
        return Task.CompletedTask;
    }

    private bool EarlierStarts => EarlierApp.IsRenamed && registry.Get(Setup.RunKey, EarlierApp.Id) is string s && EarlierApp.IsOwnCommand(s);

    internal const string OtherCopy = "This starts another copy", OffInTaskManager = "Turned off in Task Manager";

    /// <summary>Why the start at sign-in won't do what the checkbox says, or null.</summary>
    /// <param name="approved">Task Manager's own switch: an odd first byte means off.</param>
    internal static string? ProblemOf(string? command, byte[]? approved, string? me)
    {
        if (command == null) return null;
        if (approved is [var state, ..] && (state & 1) == 1) return OffInTaskManager + " under Startup apps. Turn it on there.";
        var exe = command.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (exe == null || string.Equals(exe, me, StringComparison.OrdinalIgnoreCase)) return null;
        return $"{OtherCopy}: {exe}. Click Retry to start this copy instead.";
    }
}

/// <summary>Windows' startup task of a Store package: what the package itself may ask of it.</summary>
internal interface IStartupTask
{
    Task<StartupState> StateAsync();
    Task<StartupState> EnableAsync();
    Task DisableAsync();
}

/// <summary>Windows.ApplicationModel.StartupTaskState</summary>
internal enum StartupState { Disabled = 0, DisabledByUser = 1, Enabled = 2, DisabledByPolicy = 3, EnabledByPolicy = 4 }

/// <summary>The Store version: writing to the Run key would do nothing there, so Windows has a task for it.</summary>
/// <param name="otherCopy">The Run key's command, if a copy from outside the Store starts at sign-in as well.</param>
internal sealed class StartupTaskStart(IStartupTask task, Func<string?> otherCopy) : IStartAtSignIn
{
    public async Task<(bool On, string? Note)> ReadAsync()
    {
        var state = await task.StateAsync();
        return (state is StartupState.Enabled or StartupState.EnabledByPolicy, state switch
        {
            StartupState.DisabledByUser => "Turned off in Windows. Re-enable it in Settings > Apps > Startup.",
            StartupState.DisabledByPolicy => "Disabled by your PC's administrator.",
            StartupState.EnabledByPolicy => "Enabled by your PC's administrator.",
            _ => otherCopy() is { Length: > 0 } ? "A non-Store copy of BaseDeck is also set to start at sign-in. Uninstall it in Settings > Apps or disable it in Task Manager under Startup apps." : null,
        });
    }

    public async Task SetAsync(bool on)
    {
        // What came of it is read afterwards: Windows may refuse, and then says why.
        if (on) await task.EnableAsync();
        else await task.DisableAsync();
    }
}

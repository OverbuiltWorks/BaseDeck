using System.IO;
using System.Windows.Media;

namespace BaseDeck.Games;

/// <summary>A program that runs. Path is null when Windows doesn't say; the name of its file is always known.</summary>
internal sealed record RunningProgram(int Pid, string Exe, string? Path = null, string? Package = null, string Title = "", long Started = 0)
{
    /// <summary>One of BaseDeck's own windows.</summary>
    public bool Own { get; init; }
}

/// <summary>What BaseDeck needs to know about other programs: which one is in front, and whether it still runs.</summary>
internal interface IPrograms : IDisposable
{
    /// <summary>Another window came to the front (UI thread). Only while watching.</summary>
    event Action? FrontChanged;
    void Watch(bool on);
    /// <summary>The program in front, or null when that can't be told right now.</summary>
    RunningProgram? InFront();
    bool IsRunning(RunningProgram p);
    /// <summary>Programs with a window, the last used first.</summary>
    IReadOnlyList<RunningProgram> WithWindows();
    /// <summary>The program's icon, frozen, or null. Reads the file: not on the UI thread.</summary>
    ImageSource? Icon(string path);
}

/// <summary>For the demo and the tests: programs that don't exist.</summary>
internal sealed class SimulatedPrograms : IPrograms
{
    public RunningProgram? Front = new(0, "BaseDeck.exe") { Own = true };
    public List<RunningProgram> Open = new();
    public bool Watching;
    public int Looks;

    public event Action? FrontChanged;
    public void Watch(bool on) => Watching = on;
    public RunningProgram? InFront() { Looks++; return Front; }
    public bool IsRunning(RunningProgram p) => Open.Any(o => o.Pid == p.Pid);
    public IReadOnlyList<RunningProgram> WithWindows() => Open.ToList();
    public ImageSource? Icon(string path) => null;
    public void Dispose() => Watching = false;

    /// <summary>Bring a program to the front, starting it if need be.</summary>
    public RunningProgram Show(RunningProgram p)
    {
        if (!p.Own && !IsRunning(p)) Open.Insert(0, p);
        Front = p;
        if (Watching) FrontChanged?.Invoke();
        return p;
    }

    public void Close(RunningProgram p, RunningProgram? next)
    {
        Open.RemoveAll(o => o.Pid == p.Pid);
        Front = next;
        if (Watching) FrontChanged?.Invoke();
    }

    /// <summary>One made-up game, in front for as long as the demo runs.</summary>
    public static SimulatedPrograms Demo()
    {
        var game = new RunningProgram(1, "ExampleGame.exe", @"C:\Games\Example Game\ExampleGame.exe", Title: "Example Game");
        return new() { Front = game, Open = [game, new(2, "ExampleChat.exe", @"C:\Programs\Example Chat\ExampleChat.exe", Title: "Example Chat")] };
    }
}

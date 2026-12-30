namespace BaseDeck.Input;

/// <summary>What a hotkey can do. The names are used in the settings file.</summary>
internal enum HotkeyAction { NextPreset, PreviousPreset, MicMute, NoiseControl, MixToGame, MixToChat }

/// <summary>
/// The hotkeys the user has chosen: registers them, notices the ones another program has, and changes them so that a choice that
/// doesn't work never costs the one before it. Use it from one thread.
/// </summary>
/// <param name="saved">Action to keys, as in the settings file; changed in place. Names from other versions stay as they are.</param>
internal sealed class HotkeySet : IDisposable
{
    public static readonly HotkeyAction[] Actions = Enum.GetValues<HotkeyAction>();

    private readonly IHotkeyHost _host;
    private readonly IDictionary<string, string> _saved;
    private readonly HashSet<HotkeyAction> _on = new();
    private bool _suspended, _disposed;

    public event Action<HotkeyAction>? Pressed;

    public HotkeySet(IHotkeyHost host, IDictionary<string, string> saved)
    {
        (_host, _saved) = (host, saved);
        host.Pressed += OnPressed;
        Retry();
    }

    /// <summary>The keys chosen for this, whether or not they work.</summary>
    public Hotkey? this[HotkeyAction a] => _saved.TryGetValue(a.ToString(), out var text) && Hotkey.TryParse(text, out var keys) ? keys : null;

    public bool Any => Actions.Any(a => this[a] != null);
    /// <summary>Chosen, but another program has the keys.</summary>
    public bool IsTaken(HotkeyAction a) => !_suspended && !_disposed && this[a] != null && !_on.Contains(a);

    private void OnPressed(int id) { if (!_suspended && !_disposed && _on.Contains((HotkeyAction)id)) Pressed?.Invoke((HotkeyAction)id); }

    private bool TurnOn(HotkeyAction a, Hotkey keys)
    {
        // A step of the mix is repeated while the keys are held; the others would flicker.
        if (!_host.Register((int)a, keys, repeats: a is HotkeyAction.MixToGame or HotkeyAction.MixToChat)) { _on.Remove(a); return false; }
        _on.Add(a);
        return true;
    }

    private void TurnOff(HotkeyAction a) { _host.Unregister((int)a); _on.Remove(a); }

    /// <summary>Register what isn't yet: at the start, and later, since the program that had the keys may have been closed.</summary>
    public void Retry()
    {
        if (_suspended || _disposed) return;
        foreach (var a in Actions) if (!_on.Contains(a) && this[a] is { } keys) TurnOn(a, keys);
    }

    /// <summary>Other keys for an action, or none with null.</summary>
    /// <param name="nameOf">How an action is called on screen.</param>
    /// <returns>Null, or why not: then everything is as it was.</returns>
    public string? Choose(HotkeyAction a, Hotkey? keys, Func<HotkeyAction, string> nameOf)
    {
        if (_disposed) return null;
        if (keys is not { } wanted)
        {
            TurnOff(a);
            _saved.Remove(a.ToString());
            return null;
        }
        if (wanted.Problem is string problem) return problem;
        foreach (var other in Actions) if (other != a && this[other] == wanted) return $"{wanted} is already used for \"{nameOf(other)}\".";
        var before = this[a];
        TurnOff(a);
        bool works = TurnOn(a, wanted);
        if (works && _suspended) TurnOff(a); // it was only tried
        if (!works)
        {
            if (before is { } old && !_suspended) TurnOn(a, old);
            return $"Another app already uses {wanted}. Choose different keys.";
        }
        _saved[a.ToString()] = wanted.ToString();
        return null;
    }

    /// <summary>While new keys are being recorded nothing here may take them: pressing the ones in use has to reach the recorder.</summary>
    public void Suspend()
    {
        if (_suspended || _disposed) return;
        foreach (var a in Actions) TurnOff(a);
        _suspended = true;
    }

    public void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        Retry();
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var a in Actions) TurnOff(a);
        _disposed = true;
        _host.Pressed -= OnPressed;
        _host.Dispose();
    }
}

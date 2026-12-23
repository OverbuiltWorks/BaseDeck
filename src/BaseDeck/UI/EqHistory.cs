using BaseDeck.Presets;

namespace BaseDeck.UI;

/// <summary>What was on screen at one moment.</summary>
internal sealed record EqMoment(double[] Gains, EqPreset? Preset, string Title);

/// <summary>Undo and redo for the EQ. Dragging one slider is one step.</summary>
internal sealed class EqHistory
{
    private const int Max = 50;
    private readonly List<EqMoment> _undo = new();
    private readonly Stack<EqMoment> _redo = new();
    private int _band = -1;
    private long _at;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Call before a change. <paramref name="band"/>: the slider that moves, or -1 for the whole curve.</summary>
    public void Before(EqMoment now, int band = -1, long? tick = null)
    {
        long t = tick ?? Environment.TickCount64;
        bool same = band >= 0 && band == _band && t - _at < 1000;
        _band = band;
        _at = t;
        if (same) return;
        if (_undo.Count == Max) _undo.RemoveAt(0);
        _undo.Add(now);
        _redo.Clear();
    }

    public EqMoment? Undo(EqMoment now)
    {
        if (_undo.Count == 0) return null;
        var m = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(now);
        _band = -1;
        return m;
    }

    public EqMoment? Redo(EqMoment now)
    {
        if (!_redo.TryPop(out var m)) return null;
        _undo.Add(now);
        _band = -1;
        return m;
    }
}
